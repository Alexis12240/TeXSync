var __defProp = Object.defineProperty;
var __name = (target, value) => __defProp(target, "name", { value, configurable: true });

// buzon.js
var MAX_BYTES = 16e3;
var NEW_PER_DAY = 40;
var ALL_PER_DAY = 500;
var PER_SENDER = 20;
var WARN_DAYS = 30;
var FORMATS = ["Word", "PowerPoint", "LaTeX", "PDF", "ninguno"];
var VERSION = /^\d{1,4}\.\d{1,4}\.\d{1,4}(-[a-z]{1,20}\.\d{1,5})?$/;
var SYSTEM = /^(Windows \d{1,3}\.\d{1,3}\.\d{1,6}|Linux|macOS) (X64|Arm64|X86|Arm)$/;
var NAME = /^[\w.<>`+|,]{1,400}$/;
function read(data) {
  if (typeof data !== "object" || data === null) return null;
  const { id, version, system, format, errors, code, calls, closed, text } = data;
  const names = /* @__PURE__ */ __name((list, max) => Array.isArray(list) && list.length <= max && list.every((n) => typeof n === "string" && NAME.test(n)), "names");
  if (typeof text !== "string" || text.length > 2e3 || typeof version !== "string" || !VERSION.test(version) || typeof system !== "string" || !SYSTEM.test(system) || !FORMATS.includes(format)) return null;
  if (text.trim()) return { id: "", version, system, format, text: text.trim() };
  if (typeof id !== "string" || !/^[0-9a-f]{12}$/.test(id) || typeof code !== "string" || !/^0x[0-9A-F]{8}$/.test(code) || !names(errors, 5) || errors.length === 0 || !names(calls, 30) || typeof closed !== "boolean") return null;
  return { id, version, system, format, errors, code, calls, closed, text: "" };
}
__name(read, "read");
function isNewer(a, b) {
  const parts = /* @__PURE__ */ __name((v) => {
    const [numbers, preview] = v.split("-");
    return [...numbers.split(".").map(Number), preview ? Number(preview.split(".")[1]) : Infinity];
  }, "parts");
  const [x, y] = [parts(a), parts(b)];
  const at = x.findIndex((n, i) => n !== y[i]);
  return at >= 0 && x[at] > y[at];
}
__name(isNewer, "isNewer");
var fence = /* @__PURE__ */ __name((text) => "~~~~text\n" + text.replaceAll("~~~~", "~~~") + "\n~~~~", "fence");
var last = /* @__PURE__ */ __name((name) => name.split(".").pop(), "last");
function title(report) {
  if (report.text) return `Mensaje: ${report.text.split("\n")[0].slice(0, 80).replaceAll("@", "")}`;
  const place = report.calls.find((c) => c.startsWith("TeXSync.")) ?? report.calls[0] ?? "sin sitio";
  return `${last(report.errors.at(-1))} en ${place.replace(/^TeXSync\./, "")}`.slice(0, 200) + ` [${report.id}]`;
}
__name(title, "title");
function body(report, seen) {
  const about = `- TeXSync ${report.version}
- ${report.system}
- Documento: ${report.format}`;
  if (report.text) return `${fence(report.text)}

${about}`;
  const count = /* @__PURE__ */ __name((group) => Object.entries(group).map(([name, times]) => `${name} (${times})`).join(", "), "count");
  return [
    `**Veces: ${seen.times}**${seen.closed ? `, y en ${seen.closed} TeXSync se cerr\xF3` : ""}`,
    `- Versiones: ${count(seen.versions)}
- Sistemas: ${count(seen.systems)}
- Documentos: ${count(seen.formats)}`,
    fence(`${report.errors.join(" > ")} (${report.code})
${report.calls.map((c) => "  " + c).join("\n")}`),
    "Cada vez es un equipo distinto o una versi\xF3n distinta."
  ].join("\n\n");
}
__name(body, "body");
var Buzon = class {
  static {
    __name(this, "Buzon");
  }
  #turn = Promise.resolve();
  #senders = /* @__PURE__ */ new Map();
  #day = "";
  constructor(state, env) {
    this.storage = state.storage;
    this.env = env;
  }
  async fetch(request) {
    const checks = new URL(request.url).pathname === "/llave";
    const [sender, report] = [request.headers.get("x-de") ?? "", checks ? null : await request.json()];
    const done = this.#turn.then(() => checks ? this.#checkKey() : this.#take(report, sender));
    this.#turn = done.catch(() => {
    });
    try {
      return new Response(null, { status: await done });
    } catch (problem) {
      console.error(String(problem));
      return new Response(null, { status: 502 });
    }
  }
  async #take(report, sender) {
    const day = (/* @__PURE__ */ new Date()).toISOString().slice(0, 10);
    if (day !== this.#day) {
      this.#day = day;
      this.#senders.clear();
    }
    const sent = (this.#senders.get(sender) ?? 0) + 1;
    const stored = await this.storage.get("hoy");
    const today = stored?.day === day ? stored : { day, created: 0, all: 0 };
    const known = report.id ? await this.storage.get("fallo:" + report.id) : void 0;
    if (sent > PER_SENDER || today.all >= ALL_PER_DAY || !known && today.created >= NEW_PER_DAY) return 429;
    this.#senders.set(sender, sent);
    if (known) await this.#again(known, report);
    else await this.#create(report);
    await this.storage.put("hoy", { day, created: today.created + (known ? 0 : 1), all: today.all + 1 });
    return 202;
  }
  /** Un issue, una sola vez por llave, cuando le queda poco: al vencer dejarían de llegar reportes sin que nadie lo notara. */
  async #checkKey() {
    await this.#github("GET", "/issues?per_page=1");
    const left = (Date.parse(this.expires) - Date.now()) / 864e5;
    if (left <= WARN_DAYS && await this.storage.get("avisado") !== this.expires) {
      const steps = "Los reportes dejar\xE1n de llegar ese d\xEDa. En GitHub, Settings, Developer settings, Fine-grained tokens, abre la llave y pulsa \xABRegenerate token\xBB. Luego, en Cloudflare, ponla como nuevo valor del secreto LLAVE_GITHUB del buz\xF3n. No la pegues aqu\xED.";
      await this.#github("POST", "/issues", { title: `La llave del buz\xF3n vence el ${this.expires}`, body: steps, labels: ["buz\xF3n"] });
      await this.storage.put("avisado", this.expires);
    }
    return 204;
  }
  async #create(report) {
    const seen = add({ times: 0, closed: 0, versions: {}, systems: {}, formats: {}, newest: report.version }, report);
    const issue = await this.#github("POST", "/issues", { title: title(report), body: body(report, seen), labels: [report.text ? "mensaje" : "fallo"] });
    if (report.id) await this.storage.put("fallo:" + report.id, { issue: issue.number, first: report, seen });
  }
  async #again(known, report) {
    const back = isNewer(report.version, known.seen.newest);
    const seen = add(known.seen, report);
    const issue = await this.#github("PATCH", `/issues/${known.issue}`, { body: body(known.first, seen) });
    if (back && issue.state === "closed") await this.#github("PATCH", `/issues/${known.issue}`, { state: "open" });
    await this.storage.put("fallo:" + report.id, { ...known, seen });
  }
  async #github(method, path, content) {
    const answer = await fetch(`${this.env.GITHUB_API ?? "https://api.github.com"}/repos/${this.env.REPOSITORIO}${path}`, {
      method,
      headers: { authorization: `Bearer ${this.env.LLAVE_GITHUB}`, accept: "application/vnd.github+json", "x-github-api-version": "2022-11-28", "user-agent": "TeXSync-buzon", "content-type": "application/json" },
      body: content && JSON.stringify(content)
    });
    if (!answer.ok) throw new Error(`GitHub contest\xF3 ${answer.status} a ${method} ${path}`);
    this.expires = answer.headers.get("github-authentication-token-expiration")?.slice(0, 10);
    return answer.json();
  }
};
function add(seen, report) {
  const one = /* @__PURE__ */ __name((group, name) => ({ ...group, [name]: (group[name] ?? 0) + 1 }), "one");
  return {
    times: seen.times + 1,
    closed: seen.closed + (report.closed ? 1 : 0),
    versions: one(seen.versions, report.version),
    systems: one(seen.systems, report.system),
    formats: one(seen.formats, report.format),
    newest: isNewer(report.version, seen.newest) ? report.version : seen.newest
  };
}
__name(add, "add");
var buzon_default = {
  async fetch(request, env) {
    if (request.method !== "POST") return new Response("El buz\xF3n de TeXSync recibe reportes de fallos an\xF3nimos.\n", { status: request.method === "GET" ? 200 : 405 });
    if (!(Number(request.headers.get("content-length") ?? Infinity) <= MAX_BYTES)) return new Response(null, { status: 413 });
    let report = null;
    try {
      report = read(JSON.parse(await request.text()));
    } catch {
    }
    if (!report) return new Response(null, { status: 400 });
    const box = env.BUZON.get(env.BUZON.idFromName("uno"));
    return box.fetch("https://buzon/", { method: "POST", headers: { "x-de": request.headers.get("cf-connecting-ip") ?? "" }, body: JSON.stringify(report) });
  },
  /** Cada semana, por si no llega ningún reporte. */
  async scheduled(_event, env) {
    await env.BUZON.get(env.BUZON.idFromName("uno")).fetch("https://buzon/llave");
  }
};

// ../../../../../tmp/wr/node_modules/wrangler/templates/middleware/middleware-ensure-req-body-drained.ts
var drainBody = /* @__PURE__ */ __name(async (request, env, _ctx, middlewareCtx) => {
  try {
    return await middlewareCtx.next(request, env);
  } finally {
    try {
      if (request.body !== null && !request.bodyUsed) {
        const reader = request.body.getReader();
        while (!(await reader.read()).done) {
        }
      }
    } catch (e) {
      console.error("Failed to drain the unused request body.", e);
    }
  }
}, "drainBody");
var middleware_ensure_req_body_drained_default = drainBody;

// ../../../../../tmp/wr/node_modules/wrangler/templates/middleware/middleware-scheduled.ts
var scheduled = /* @__PURE__ */ __name(async (request, env, _ctx, middlewareCtx) => {
  const url = new URL(request.url);
  if (url.pathname === "/__scheduled") {
    const cron = url.searchParams.get("cron") ?? "";
    await middlewareCtx.dispatch("scheduled", { cron });
    return new Response("Ran scheduled event");
  }
  const resp = await middlewareCtx.next(request, env);
  if (request.headers.get("referer")?.endsWith("/__scheduled") && url.pathname === "/favicon.ico" && resp.status === 500) {
    return new Response(null, { status: 404 });
  }
  return resp;
}, "scheduled");
var middleware_scheduled_default = scheduled;

// ../../../../../tmp/wr/node_modules/wrangler/templates/middleware/middleware-miniflare3-json-error.ts
function reduceError(e) {
  return {
    name: e?.name,
    message: e?.message ?? String(e),
    stack: e?.stack,
    cause: e?.cause === void 0 ? void 0 : reduceError(e.cause)
  };
}
__name(reduceError, "reduceError");
var jsonError = /* @__PURE__ */ __name(async (request, env, _ctx, middlewareCtx) => {
  try {
    return await middlewareCtx.next(request, env);
  } catch (e) {
    const error = reduceError(e);
    const body2 = JSON.stringify(error);
    const headers = {
      "Content-Type": "application/json",
      "MF-Experimental-Error-Stack": "true"
    };
    const encoded = encodeURIComponent(body2);
    if (encoded.length <= 8192) {
      headers["MF-Experimental-Error-Stack-Payload"] = encoded;
    }
    return new Response(body2, { status: 500, headers });
  }
}, "jsonError");
var middleware_miniflare3_json_error_default = jsonError;

// .wrangler/tmp/bundle-AYBk1J/middleware-insertion-facade.js
var __INTERNAL_WRANGLER_MIDDLEWARE__ = [
  middleware_ensure_req_body_drained_default,
  middleware_scheduled_default,
  middleware_miniflare3_json_error_default
];
var middleware_insertion_facade_default = buzon_default;

// ../../../../../tmp/wr/node_modules/wrangler/templates/middleware/common.ts
var __facade_middleware__ = [];
function __facade_register__(...args) {
  __facade_middleware__.push(...args.flat());
}
__name(__facade_register__, "__facade_register__");
function __facade_invokeChain__(request, env, ctx, dispatch, middlewareChain) {
  const [head, ...tail] = middlewareChain;
  const middlewareCtx = {
    dispatch,
    next(newRequest, newEnv) {
      return __facade_invokeChain__(newRequest, newEnv, ctx, dispatch, tail);
    }
  };
  return head(request, env, ctx, middlewareCtx);
}
__name(__facade_invokeChain__, "__facade_invokeChain__");
function __facade_invoke__(request, env, ctx, dispatch, finalMiddleware) {
  return __facade_invokeChain__(request, env, ctx, dispatch, [
    ...__facade_middleware__,
    finalMiddleware
  ]);
}
__name(__facade_invoke__, "__facade_invoke__");

// .wrangler/tmp/bundle-AYBk1J/middleware-loader.entry.ts
var __Facade_ScheduledController__ = class ___Facade_ScheduledController__ {
  constructor(scheduledTime, cron, noRetry) {
    this.scheduledTime = scheduledTime;
    this.cron = cron;
    this.#noRetry = noRetry;
  }
  scheduledTime;
  cron;
  static {
    __name(this, "__Facade_ScheduledController__");
  }
  #noRetry;
  noRetry() {
    if (!(this instanceof ___Facade_ScheduledController__)) {
      throw new TypeError("Illegal invocation");
    }
    this.#noRetry();
  }
};
function wrapExportedHandler(worker) {
  if (__INTERNAL_WRANGLER_MIDDLEWARE__ === void 0 || __INTERNAL_WRANGLER_MIDDLEWARE__.length === 0) {
    return worker;
  }
  for (const middleware of __INTERNAL_WRANGLER_MIDDLEWARE__) {
    __facade_register__(middleware);
  }
  const fetchDispatcher = /* @__PURE__ */ __name(function(request, env, ctx) {
    if (worker.fetch === void 0) {
      throw new Error("Handler does not export a fetch() function.");
    }
    return worker.fetch(request, env, ctx);
  }, "fetchDispatcher");
  return {
    ...worker,
    fetch(request, env, ctx) {
      const dispatcher = /* @__PURE__ */ __name(function(type, init) {
        if (type === "scheduled" && worker.scheduled !== void 0) {
          const controller = new __Facade_ScheduledController__(
            Date.now(),
            init.cron ?? "",
            () => {
            }
          );
          return worker.scheduled(controller, env, ctx);
        }
      }, "dispatcher");
      return __facade_invoke__(request, env, ctx, dispatcher, fetchDispatcher);
    }
  };
}
__name(wrapExportedHandler, "wrapExportedHandler");
function wrapWorkerEntrypoint(klass) {
  if (__INTERNAL_WRANGLER_MIDDLEWARE__ === void 0 || __INTERNAL_WRANGLER_MIDDLEWARE__.length === 0) {
    return klass;
  }
  for (const middleware of __INTERNAL_WRANGLER_MIDDLEWARE__) {
    __facade_register__(middleware);
  }
  return class extends klass {
    #fetchDispatcher = /* @__PURE__ */ __name((request, env, ctx) => {
      this.env = env;
      this.ctx = ctx;
      if (super.fetch === void 0) {
        throw new Error("Entrypoint class does not define a fetch() function.");
      }
      return super.fetch(request);
    }, "#fetchDispatcher");
    #dispatcher = /* @__PURE__ */ __name((type, init) => {
      if (type === "scheduled" && super.scheduled !== void 0) {
        const controller = new __Facade_ScheduledController__(
          Date.now(),
          init.cron ?? "",
          () => {
          }
        );
        return super.scheduled(controller);
      }
    }, "#dispatcher");
    fetch(request) {
      return __facade_invoke__(
        request,
        this.env,
        this.ctx,
        this.#dispatcher,
        this.#fetchDispatcher
      );
    }
  };
}
__name(wrapWorkerEntrypoint, "wrapWorkerEntrypoint");
var WRAPPED_ENTRY;
if (typeof middleware_insertion_facade_default === "object") {
  WRAPPED_ENTRY = wrapExportedHandler(middleware_insertion_facade_default);
} else if (typeof middleware_insertion_facade_default === "function") {
  WRAPPED_ENTRY = wrapWorkerEntrypoint(middleware_insertion_facade_default);
}
var middleware_loader_entry_default = WRAPPED_ENTRY;
export {
  Buzon,
  __INTERNAL_WRANGLER_MIDDLEWARE__,
  middleware_loader_entry_default as default,
  isNewer,
  read
};
//# sourceMappingURL=buzon.js.map
