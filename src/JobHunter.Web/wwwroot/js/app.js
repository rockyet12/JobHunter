/* =========================================================================
   JobHunter — SPA sin frameworks.
   Reglas de seguridad: TODO dato de la API entra al DOM con textContent o
   createElement + setAttribute validado. Jamás se inyecta HTML crudo de la API.
   ========================================================================= */
(() => {
  "use strict";

  document.documentElement.classList.remove("no-js");

  /* --------------------------------------------------------- constantes */
  const API = {
    health: "/api/health",
    profile: "/api/profile",
    search: "/api/search",
    jobs: "/api/jobs",
    report: "/api/report"
  };

  const VERDICT = {
    StrongFit: { label: "Encaje fuerte", className: "badge--strong", jobClass: "job--strong", color: "var(--fit-strong)" },
    GoodFit: { label: "Buen encaje", className: "badge--good", jobClass: "job--good", color: "var(--fit-good)" },
    Stretch: { label: "Alcanzable", className: "badge--stretch", jobClass: "job--stretch", color: "var(--fit-stretch)" },
    Skip: { label: "Descartado", className: "badge--skip", jobClass: "job--skip", color: "var(--fit-skip)" }
  };

  const SENIORITY = {
    Unknown: "—",
    Intern: "Pasante",
    Junior: "Junior",
    Mid: "Semi senior",
    Senior: "Senior",
    Staff: "Staff",
    Lead: "Lead"
  };

  const SCOPE = {
    Unknown: "—",
    Worldwide: "Mundial",
    GlobalTimezones: "Franjas globales",
    Latam: "LATAM",
    Americas: "América",
    Europe: "Europa",
    Apac: "APAC",
    CountrySpecific: "País específico"
  };

  const EMPTY = "—";
  const DATE_FMT = new Intl.DateTimeFormat("es-AR", { day: "2-digit", month: "short", year: "numeric" });

  /** Etiquetas de región canónicas (AGENTS.md) traducidas para mostrar. */
  const REGION_LABEL = {
    worldwide: "Mundial",
    global: "Mundial",
    latam: "LATAM",
    latinoamerica: "LATAM",
    "latinoamérica": "LATAM",
    americas: "América",
    america: "América",
    "américa": "América",
    europe: "Europa",
    europa: "Europa",
    apac: "APAC",
    asia: "APAC",
    africa: "África",
    "áfrica": "África",
    argentina: "Argentina",
    brazil: "Brasil",
    brasil: "Brasil",
    mexico: "México",
    "méxico": "México",
    chile: "Chile",
    colombia: "Colombia",
    spain: "España",
    españa: "España"
  };

  /** Períodos salariales de las fuentes, normalizados a español. */
  const PERIOD_LABEL = {
    year: "año",
    yearly: "año",
    annual: "año",
    annually: "año",
    "per year": "año",
    month: "mes",
    monthly: "mes",
    "per month": "mes",
    hour: "hora",
    hourly: "hora",
    "per hour": "hora",
    day: "día",
    daily: "día"
  };

  function regionLabel(value) {
    if (typeof value !== "string") return null;
    const clean = value.replace(/\s+/g, " ").trim();
    if (!clean) return null;
    return REGION_LABEL[clean.toLowerCase()] || clean;
  }

  function periodLabel(value) {
    if (typeof value !== "string") return "";
    const clean = value.replace(/\s+/g, " ").trim().toLowerCase();
    if (!clean) return "";
    return PERIOD_LABEL[clean] || clean;
  }

  /* -------------------------------------------------------------- estado */
  const state = {
    allJobs: [],
    filtered: [],
    verdict: "all",
    sort: "score",
    minScore: 45,
    maxResults: 40,
    summary: null,
    busy: false
  };

  const dom = {};
  const refs = [
    "search-form", "min-score", "min-score-output", "max-results", "search-submit",
    "search-status", "search-error", "search-error-title", "search-error-body",
    "sources-status", "sources-status-list", "results", "results-empty", "results-summary",
    "verdict-filter", "sort-order", "profile-card", "report-result", "health-chip",
    "stat-sources", "stat-report", "stat-threshold", "stat-evidence", "source-list", "topbar"
  ];

  /* ----------------------------------------------------------- utilidades */

  /** Crea un elemento con clase, texto (textContent) y atributos validados. */
  function el(tag, className, text) {
    const node = document.createElement(tag);
    if (className) node.className = className;
    if (text !== undefined && text !== null) node.textContent = String(text);
    return node;
  }

  /** Sólo aceptamos URLs http(s) para enlaces de terceros. */
  function safeUrl(value) {
    if (typeof value !== "string") return null;
    const trimmed = value.trim();
    if (!trimmed) return null;
    try {
      const parsed = new URL(trimmed, window.location.origin);
      if (parsed.protocol === "http:" || parsed.protocol === "https:") return parsed.href;
      return null;
    } catch {
      return null;
    }
  }

  /** Texto visible y saneado: colapsa espacios y descarta vacíos. */
  function text(value, fallback = EMPTY) {
    if (value === null || value === undefined) return fallback;
    const out = String(value).replace(/\s+/g, " ").trim();
    return out.length ? out : fallback;
  }

  function isEmpty(value) {
    return value === null || value === undefined || String(value).trim() === "" || String(value) === EMPTY;
  }

  function formatDate(value) {
    if (!value || typeof value !== "string") return EMPTY;
    const date = new Date(value);
    if (Number.isNaN(date.getTime())) return EMPTY;
    // Fechas por defecto del tipo 0001-01-01 no son datos reales.
    if (date.getUTCFullYear() <= 1) return EMPTY;
    return DATE_FMT.format(date);
  }

  function formatSalary(job) {
    const min = job.salaryMin;
    const max = job.salaryMax;
    const hasMin = typeof min === "number";
    const hasMax = typeof max === "number";
    if (!hasMin && !hasMax) return EMPTY;

    const currency = text(job.salaryCurrency, "").toUpperCase();
    const period = periodLabel(job.salaryPeriod);
    const fmt = (n) => new Intl.NumberFormat("es-AR", { maximumFractionDigits: 0 }).format(n);

    let range;
    if (hasMin && hasMax) range = `${fmt(min)} – ${fmt(max)}`;
    else if (hasMax) range = `hasta ${fmt(max)}`;
    else range = `desde ${fmt(min)}`;

    return [currency, range, period ? `por ${period}` : ""].filter(Boolean).join(" ").trim();
  }

  function plural(count, singular, pluralForm) {
    return `${count} ${count === 1 ? singular : pluralForm}`;
  }

  async function parseError(response) {
    const fallback = `Error ${response.status}${response.statusText ? ` · ${response.statusText}` : ""}`;
    try {
      const contentType = response.headers.get("content-type") || "";
      if (contentType.includes("json")) {
        const body = await response.json();
        if (!body) return fallback;
        // ProblemDetails usa title/detail; otros endpoints devuelven { error }.
        const parts = [body.title, body.detail || body.error].filter((p) => typeof p === "string" && p.trim());
        return parts.length ? parts.join(" — ") : fallback;
      }
      const raw = await response.text();
      return raw.trim() ? `${fallback}: ${raw.trim().slice(0, 300)}` : fallback;
    } catch {
      return fallback;
    }
  }

  /* -------------------------------------------------------------- arranque */
  document.addEventListener("DOMContentLoaded", () => {
    refs.forEach((id) => { dom[id] = document.getElementById(id); });

    bindSearchForm();
    bindFilters();
    bindReportButtons();
    setupReveal();
    setupTopbar();
    setupScrollSpy();

    updateSliderFill();
    updateThresholdDisplay();

    loadHealth();
    loadProfile();
  });

  /* ------------------------------------------------------------- sección 1 */

  function updateSliderFill() {
    const slider = dom["min-score"];
    if (!slider) return;
    const min = Number(slider.min || 0);
    const max = Number(slider.max || 100);
    const value = Number(slider.value);
    const pct = ((value - min) / (max - min)) * 100;
    slider.style.setProperty("--slider-fill", `${pct}%`);
  }

  function updateThresholdDisplay() {
    state.minScore = Number(dom["min-score"]?.value ?? 45);
    state.maxResults = Number(dom["max-results"]?.value ?? 40);
    if (dom["min-score-output"]) dom["min-score-output"].textContent = String(state.minScore);
    if (dom["stat-threshold"]) dom["stat-threshold"].textContent = String(state.minScore);
  }

  async function loadHealth() {
    const chip = dom["health-chip"];
    try {
      const response = await fetch(API.health, { headers: { Accept: "application/json" } });
      if (!response.ok) throw new Error(await parseError(response));
      const data = await response.json();

      const sources = Array.isArray(data?.sources) ? data.sources.filter((s) => typeof s === "string" && s.trim()) : [];

      if (chip) {
        chip.dataset.state = "ok";
        chip.textContent = sources.length ? "En línea" : "Sin fuentes";
      }
      if (dom["stat-sources"]) dom["stat-sources"].textContent = String(sources.length);
      renderEvidenceStat(data?.evidence);

      const list = dom["source-list"];
      if (list) {
        list.replaceChildren();
        if (!sources.length) {
          list.append(el("li", "source-list__empty", "No hay fuentes de empleo registradas."));
        } else {
          sources.forEach((name) => list.append(el("li", "source-tag", name)));
        }
      }
    } catch (error) {
      if (chip) {
        chip.dataset.state = "down";
        chip.textContent = "API sin respuesta";
      }
      if (dom["stat-sources"]) dom["stat-sources"].textContent = EMPTY;
      renderEvidenceStat(null);
      const list = dom["source-list"];
      if (list) {
        list.replaceChildren();
        list.append(el("li", "source-list__empty", `No se pudo consultar /api/health: ${error.message}`));
      }
    }
  }

  /**
   * Resume los flags de evidencia de /api/health. Si la API no los manda (versión vieja
   * o error), se muestra "—": nunca se inventa una disponibilidad que no existe.
   */
  function renderEvidenceStat(evidence) {
    const target = dom["stat-evidence"];
    if (!target) return;

    if (!evidence || typeof evidence !== "object") {
      target.textContent = EMPTY;
      target.removeAttribute("title");
      return;
    }

    const tags = [];
    if (evidence.github === true) tags.push("GitHub");
    if (evidence.linkedin === true) tags.push("LinkedIn");

    if (tags.length) {
      target.textContent = tags.join(" · ");
      target.setAttribute("title", "Snapshots detectados en el perfil");
    } else if (evidence.profile === true) {
      target.textContent = "Sin snapshots";
      target.setAttribute("title", "Hay perfil, pero sin snapshot de GitHub ni de LinkedIn");
    } else {
      target.textContent = EMPTY;
      target.removeAttribute("title");
    }
  }

  /* ------------------------------------------------- sección 2: buscar */

  function bindSearchForm() {
    const slider = dom["min-score"];
    if (slider) {
      slider.addEventListener("input", () => {
        updateSliderFill();
        updateThresholdDisplay();
      });
    }

    const maxInput = dom["max-results"];
    if (maxInput) {
      maxInput.addEventListener("change", () => {
        const clamped = Math.min(500, Math.max(1, Number(maxInput.value) || 40));
        maxInput.value = String(clamped);
        updateThresholdDisplay();
      });
    }

    dom["search-form"]?.addEventListener("submit", (event) => {
      event.preventDefault();
      runSearch();
    });
  }

  function setSearchBusy(busy) {
    state.busy = busy;
    const button = dom["search-submit"];
    if (button) {
      button.setAttribute("aria-busy", String(busy));
      button.disabled = busy;
    }
    if (dom.results) dom.results.setAttribute("aria-busy", String(busy));
  }

  function setSearchStatus(message) {
    if (dom["search-status"]) dom["search-status"].textContent = message;
  }

  function showError(title, body) {
    if (dom["search-error-title"]) dom["search-error-title"].textContent = title;
    if (dom["search-error-body"]) dom["search-error-body"].textContent = body;
    if (dom["search-error"]) dom["search-error"].hidden = false;
  }

  function hideError() {
    if (dom["search-error"]) dom["search-error"].hidden = true;
  }

  function renderSkeletons(count = 4) {
    const container = dom.results;
    if (!container) return;
    container.replaceChildren();
    for (let i = 0; i < count; i += 1) {
      const card = el("div", "skeleton");
      const head = el("div", "skeleton__head");
      head.append(el("span", "sk sk--ring"));
      const body = el("div", "skeleton__body");
      body.append(el("span", "sk sk--title"), el("span", "sk sk--line"), el("span", "sk sk--short"));
      head.append(body);
      const row = el("div", "sk-row");
      row.append(el("span", "sk sk--pill"), el("span", "sk sk--pill"), el("span", "sk sk--pill"));
      card.append(head, row);
      container.append(card);
    }
  }

  async function runSearch() {
    if (state.busy) return;

    updateThresholdDisplay();
    hideError();
    setSourcesStatus([]);
    setSearchBusy(true);
    setSearchStatus("Escaneando fuentes remotas y puntuando avisos…");
    renderSkeletons(4);

    const url = `${API.search}?minScore=${encodeURIComponent(state.minScore)}&maxResults=${encodeURIComponent(state.maxResults)}`;

    try {
      const response = await fetch(url, { headers: { Accept: "application/json" } });

      if (response.status === 409) {
        throw new Error("Falta el perfil del candidato. Generalo con tools/profile.mjs o colocá data/profile.json y reintentá.");
      }
      if (response.status === 504) {
        throw new Error("La búsqueda tardó demasiado. Probá de nuevo o bajá la cantidad de fuentes.");
      }
      if (!response.ok) {
        throw new Error(await parseError(response));
      }

      const report = await response.json();
      applyReport(report);
    } catch (error) {
      renderEmpty("La búsqueda falló", "Revisá el mensaje de error y volvé a intentar. Los resultados anteriores siguen abajo si los hubo.");
      showError("No se pudo completar la búsqueda", error.message || String(error));
      setSearchStatus("Búsqueda con error.");
    } finally {
      setSearchBusy(false);
    }
  }

  function applyReport(report) {
    const jobs = Array.isArray(report?.jobs) ? report.jobs : [];
    state.summary = report;
    state.allJobs = jobs.filter((s) => s && s.job);

    const generated = report?.generatedAt ? formatDate(report.generatedAt) : null;
    if (dom["stat-report"] && generated) dom["stat-report"].textContent = generated;

    // Fuentes caídas: se muestran explícitamente, nunca se ocultan.
    const failed = Array.isArray(report?.sources)
      ? report.sources.filter((s) => s && s.ok === false)
      : [];
    setSourcesStatus(failed);

    renderResults();
  }

  function setSourcesStatus(failed) {
    const box = dom["sources-status"];
    const list = dom["sources-status-list"];
    if (!box || !list) return;

    if (!failed.length) {
      box.hidden = true;
      list.replaceChildren();
      return;
    }

    list.replaceChildren();
    failed.forEach((source) => {
      const li = el("li");
      li.append(el("span", "sources-status__name", text(source.source, "fuente")));
      const reason = text(source.error, "sin detalle del error");
      li.append(el("span", "sources-status__error", reason));
      list.append(li);
    });
    box.hidden = false;
  }

  /* ----------------------------------------------- sección 3: resultados */

  function bindFilters() {
    const group = dom["verdict-filter"];
    if (group) {
      group.addEventListener("click", (event) => {
        const button = event.target.closest("[data-verdict]");
        if (!button) return;
        state.verdict = button.dataset.verdict;
        Array.from(group.querySelectorAll("[data-verdict]")).forEach((node) => {
          const active = node === button;
          node.classList.toggle("is-active", active);
          node.setAttribute("aria-checked", String(active));
        });
        renderResults();
      });

      group.addEventListener("keydown", (event) => {
        if (!["ArrowLeft", "ArrowRight", "ArrowUp", "ArrowDown"].includes(event.key)) return;
        const buttons = Array.from(group.querySelectorAll("[data-verdict]"));
        const current = buttons.indexOf(document.activeElement);
        if (current < 0) return;
        event.preventDefault();
        const dir = event.key === "ArrowRight" || event.key === "ArrowDown" ? 1 : -1;
        const next = buttons[(current + dir + buttons.length) % buttons.length];
        next.focus();
        next.click();
      });
    }

    dom["sort-order"]?.addEventListener("change", () => {
      state.sort = dom["sort-order"].value;
      renderResults();
    });
  }

  function computeFiltered() {
    let jobs = state.allJobs.slice();

    if (state.verdict !== "all") {
      jobs = jobs.filter((entry) => entry?.score?.verdict === state.verdict);
    }

    if (state.sort === "date") {
      jobs.sort((a, b) => {
        const da = a?.job?.publishedAt ? Date.parse(a.job.publishedAt) || 0 : 0;
        const db = b?.job?.publishedAt ? Date.parse(b.job.publishedAt) || 0 : 0;
        return db - da;
      });
    } else {
      jobs.sort((a, b) => (b?.score?.total || 0) - (a?.score?.total || 0));
    }

    return jobs;
  }

  function updateCounts() {
    const counts = { all: state.allJobs.length, StrongFit: 0, GoodFit: 0, Stretch: 0, Skip: 0 };
    state.allJobs.forEach((entry) => {
      const verdict = entry?.score?.verdict;
      if (verdict && verdict in counts) counts[verdict] += 1;
    });
    document.querySelectorAll("[data-count]").forEach((node) => {
      const key = node.dataset.count;
      node.textContent = String(counts[key] ?? 0);
    });
  }

  function renderEmpty(title, body) {
    const container = dom.results;
    if (!container) return;
    const box = el("div", "empty");
    box.append(el("p", "empty__title", title));

    const bodyNode = el("p", "empty__body");
    if (body) {
      bodyNode.textContent = body;
    } else {
      bodyNode.append(document.createTextNode("Ajustá el puntaje mínimo en "));
      const link = el("a", null, "Buscar");
      link.setAttribute("href", "#buscar");
      bodyNode.append(link, document.createTextNode(" y lanzá el escaneo."));
    }
    box.append(bodyNode);
    container.replaceChildren(box);
  }

  function renderResults() {
    const container = dom.results;
    if (!container) return;

    updateCounts();

    if (!state.allJobs.length) {
      renderEmpty(
        "Sin resultados elegibles por ahora",
        "No hay avisos que superen el umbral con región cubierta. Probá bajar el puntaje mínimo o volvé a buscar más tarde."
      );
      if (dom["results-summary"]) {
        dom["results-summary"].textContent = "La última búsqueda no devolvió avisos elegibles.";
      }
      return;
    }

    const jobs = computeFiltered();
    state.filtered = jobs;

    const eligible = state.summary?.eligibleCount;
    const discarded = state.summary?.discardedCount;
    const strong = state.summary?.strongFitCount;

    if (dom["results-summary"]) {
      const parts = [];
      parts.push(`${plural(jobs.length, "aviso visible", "avisos visibles")}`);
      if (typeof eligible === "number") parts.push(`${eligible} elegibles`);
      if (typeof strong === "number" && strong > 0) parts.push(`${strong} con encaje fuerte`);
      if (typeof discarded === "number" && discarded > 0) parts.push(`${discarded} descartados`);
      dom["results-summary"].textContent = parts.join(" · ");
    }

    if (!jobs.length) {
      const label = VERDICT[state.verdict]?.label || state.verdict;
      renderEmpty(
        `Sin avisos en “${label}”`,
        "Hay resultados, pero ninguno con ese veredicto. Cambiá el filtro para verlos."
      );
      return;
    }

    container.replaceChildren();
    jobs.forEach((entry, index) => {
      const card = buildJobCard(entry);
      // Escalonado sutil de entrada, acotado para no demorar la última card.
      card.style.animationDelay = `${Math.min(index, 9) * 45}ms`;
      container.append(card);
    });
  }

  function buildJobCard(entry) {
    const job = entry.job || {};
    const score = entry.score || {};
    const verdictKey = score.verdict && VERDICT[score.verdict] ? score.verdict : "Skip";
    const verdict = VERDICT[verdictKey];
    const total = Number.isFinite(Number(score.total)) ? Math.max(0, Math.min(100, Number(score.total))) : 0;

    const card = el("article", `job ${verdict.jobClass}`);
    card.setAttribute("aria-label", `${text(job.title, "Aviso")} en ${text(job.company, "empresa")}, puntaje ${total} de 100`);

    /* --- cabecera: anillo + títulos ----------------------------------- */
    const head = el("div", "job__head");

    const ring = el("div", "score-ring");
    ring.style.setProperty("--pct", String(total));
    ring.style.setProperty("--ring-color", verdict.color);
    ring.setAttribute("role", "img");
    ring.setAttribute("aria-label", `Puntaje de encaje: ${total} de 100`);
    ring.append(el("span", "score-ring__value", String(total)));

    const titles = el("div", "job__titles");
    const title = el("h3", "job__title");
    const url = safeUrl(job.url);
    if (url) {
      const link = el("a", null, text(job.title, "Aviso sin título"));
      link.setAttribute("href", url);
      link.setAttribute("target", "_blank");
      link.setAttribute("rel", "noopener noreferrer");
      title.append(link);
    } else {
      title.textContent = text(job.title, "Aviso sin título");
    }
    titles.append(title, el("p", "job__company", text(job.company, "Empresa no informada")));

    const badges = el("div", "job__badges");
    badges.append(el("span", `badge badge--verdict ${verdict.className}`, verdict.label));

    if (job.isRemote) {
      const remoteBadge = el("span", "badge badge--remote");
      remoteBadge.append(el("span", "badge__dot"));
      remoteBadge.append(document.createTextNode(SCOPE[job.remoteScope] || "Remoto"));
      badges.append(remoteBadge);
    }
    titles.append(badges);

    head.append(ring, titles);

    /* --- metadatos ---------------------------------------------------- */
    const meta = el("div", "job__meta");
    meta.append(
      buildMeta("Región", regionsText(job)),
      buildMeta("Seniority", SENIORITY[job.seniority] || EMPTY),
      buildMeta("Salario", formatSalary(job)),
      buildMeta("Publicado", formatDate(job.publishedAt))
    );

    /* --- skills matcheadas -------------------------------------------- */
    const skills = Array.isArray(score.matchedSkills) ? score.matchedSkills.filter((s) => typeof s === "string" && s.trim()) : [];
    const skillBox = el("div", "skills");
    if (skills.length) {
      skillBox.append(el("span", "skills__caption", "Skills que coinciden"));
      skills.slice(0, 8).forEach((skill) => skillBox.append(el("span", "skill", skill)));
      if (skills.length > 8) skillBox.append(el("span", "skill", `+${skills.length - 8}`));
    } else {
      skillBox.append(el("span", "skills__caption", "Skills que coinciden"));
      skillBox.append(el("span", "meta__value meta__value--empty", "Sin coincidencias de skills"));
    }

    /* --- pie: fuente + postularse ------------------------------------- */
    const foot = el("div", "job__foot");
    foot.append(el("span", "job__source", text(job.source, "fuente desconocida")));

    if (url) {
      const apply = el("a", "apply-btn");
      apply.setAttribute("href", url);
      apply.setAttribute("target", "_blank");
      apply.setAttribute("rel", "noopener noreferrer");
      apply.setAttribute("aria-label", `Postularme a ${text(job.title, "este aviso")} en ${text(job.company, "la empresa")} (se abre en una pestaña nueva)`);
      apply.append(document.createTextNode("Postularme"));
      apply.append(el("span", "apply-btn__arrow", "↗"));
      foot.append(apply);
    } else {
      const disabled = el("span", "apply-btn");
      disabled.setAttribute("aria-disabled", "true");
      disabled.style.opacity = "0.5";
      disabled.style.cursor = "not-allowed";
      disabled.textContent = "Sin enlace";
      foot.append(disabled);
    }

    card.append(head, meta, skillBox, foot);
    return card;
  }

  function regionsText(job) {
    const regions = Array.isArray(job.regions)
      ? job.regions.map(regionLabel).filter((r) => typeof r === "string" && r.length)
      : [];
    if (regions.length) return Array.from(new Set(regions)).join(", ");
    const scope = SCOPE[job.remoteScope];
    return scope && scope !== EMPTY ? scope : EMPTY;
  }

  function buildMeta(label, value) {
    const wrap = el("div", "meta");
    wrap.append(el("span", "meta__label", label));
    const isEmptyValue = isEmpty(value);
    wrap.append(el("span", `meta__value${isEmptyValue ? " meta__value--empty" : ""}`, isEmptyValue ? EMPTY : value));
    return wrap;
  }

  /* --------------------------------------------------- sección 4: perfil */

  async function loadProfile() {
    const container = dom["profile-card"];
    if (!container) return;

    try {
      const response = await fetch(API.profile, { headers: { Accept: "application/json" } });

      if (response.status === 404) {
        renderProfileMissing(container);
        return;
      }
      if (!response.ok) {
        throw new Error(await parseError(response));
      }

      const profile = await response.json();
      renderProfile(container, profile);
    } catch (error) {
      container.replaceChildren();
      const box = el("div", "empty");
      box.append(el("p", "empty__title", "No se pudo cargar el perfil"));
      box.append(el("p", "empty__body", error.message || String(error)));
      container.append(box);
    }
  }

  function renderProfileMissing(container) {
    container.replaceChildren();
    const box = el("div", "empty");
    box.append(el("p", "empty__title", "Todavía no hay perfil de candidato"));
    box.append(el(
      "p",
      "empty__body",
      "La búsqueda responde 409 hasta que exista. Generalo con tools/profile.mjs o colocá data/profile.json y recargá la página."
    ));
    container.append(box);
  }

  function renderProfile(container, profile) {
    container.replaceChildren();

    const head = el("div", "profile__head");

    const id = el("div", "profile__id");
    id.append(el("h3", "profile__name", text(profile.name, "Candidato")));
    if (!isEmpty(profile.headline)) id.append(el("p", "profile__headline", profile.headline));

    const loc = el("div", "profile__loc");
    if (!isEmpty(profile.location)) loc.append(el("span", null, profile.location));
    if (!isEmpty(profile.timeZoneId)) loc.append(el("span", null, `· ${profile.timeZoneId}`));
    if (typeof profile.utcOffsetMinutes === "number") {
      const sign = profile.utcOffsetMinutes < 0 ? "-" : "+";
      const abs = Math.abs(profile.utcOffsetMinutes);
      loc.append(el("span", null, `· UTC${sign}${Math.floor(abs / 60)}:${String(abs % 60).padStart(2, "0")}`));
    }
    if (loc.childNodes.length) id.append(loc);

    const metrics = el("div", "profile__metrics");
    metrics.append(buildMetric(String(profile.yearsExperience ?? 0), "Años de exp."));
    metrics.append(buildMetric(String(Array.isArray(profile.projects) ? profile.projects.length : 0), "Proyectos"));
    metrics.append(buildMetric(String(countSkills(profile)), "Skills"));

    head.append(id, metrics);
    container.append(head);

    const grid = el("div", "profile__grid");

    /* Columna 1: skills + proyectos */
    const left = el("div", "profile__block");

    if (Array.isArray(profile.skillGroups) && profile.skillGroups.length) {
      left.append(el("p", "profile__block-title", "Stack"));
      profile.skillGroups.forEach((group) => {
        if (!group) return;
        const wrap = el("div", "skill-group");
        wrap.append(el("p", "skill-group__title", text(group.title, "Grupo")));
        const list = el("div", "pill-list");
        (Array.isArray(group.items) ? group.items : []).forEach((item) => {
          if (typeof item === "string" && item.trim()) list.append(el("span", "pill pill--accent", item));
        });
        wrap.append(list);
        left.append(wrap);
      });
    }

    if (Array.isArray(profile.projects) && profile.projects.length) {
      left.append(el("p", "profile__block-title", "Evidencia de proyectos"));
      profile.projects.slice(0, 6).forEach((project) => {
        if (!project) return;
        const card = el("div", "project");
        card.append(el("p", "project__name", text(project.name, "Proyecto")));
        if (!isEmpty(project.tagline)) card.append(el("p", "project__tagline", project.tagline));
        const stack = el("div", "project__stack");
        (Array.isArray(project.stack) ? project.stack : []).slice(0, 8).forEach((tech) => {
          if (typeof tech === "string" && tech.trim()) stack.append(el("span", "pill", tech));
        });
        if (stack.childNodes.length) card.append(stack);
        left.append(card);
      });
    }

    /* Columna 2: títulos, disponibilidad, idiomas */
    const right = el("div", "profile__block");

    if (Array.isArray(profile.preferredTitles) && profile.preferredTitles.length) {
      right.append(el("p", "profile__block-title", "Roles objetivo"));
      const list = el("div", "pill-list");
      profile.preferredTitles.forEach((title) => {
        if (typeof title === "string" && title.trim()) list.append(el("span", "pill", title));
      });
      right.append(list);
    }

    if (Array.isArray(profile.availability) && profile.availability.length) {
      const wrap = el("div");
      wrap.append(el("p", "profile__block-title", "Disponibilidad"));
      const box = el("div", "availability");
      profile.availability.forEach((slot) => {
        if (!slot) return;
        const row = el("div", "availability__row");
        row.append(el("span", "availability__label", text(slot.label, "—")));
        row.append(el("span", "availability__value", text(slot.value, EMPTY)));
        box.append(row);
      });
      wrap.append(box);
      right.append(wrap);
    }

    if (Array.isArray(profile.languages) && profile.languages.length) {
      right.append(el("p", "profile__block-title", "Idiomas"));
      const list = el("div", "pill-list");
      profile.languages.forEach((lang) => {
        if (typeof lang === "string" && lang.trim()) list.append(el("span", "pill", lang));
      });
      right.append(list);
    }

    grid.append(left, right);
    container.append(grid);

    // Evidencia externa: sólo se dibuja lo que el perfil realmente trae.
    const evidence = buildEvidence(profile);
    if (evidence) container.append(evidence);
  }

  /* ------------------------------------ evidencia externa (GitHub/LinkedIn) */

  /** Bloque de evidencia externa. Devuelve null si no hay ningún snapshot. */
  function buildEvidence(profile) {
    const wrap = el("div", "profile__evidence");
    const github = buildGitHubBlock(profile.github);
    const linkedin = buildLinkedInBlock(profile.linkedin);
    if (github) wrap.append(github);
    if (linkedin) wrap.append(linkedin);
    return wrap.childNodes.length ? wrap : null;
  }

  /** Enlace externo seguro: misma política que el resto de la UI. */
  function externalLink(className, label, url) {
    const link = el("a", className);
    link.setAttribute("href", url);
    link.setAttribute("target", "_blank");
    link.setAttribute("rel", "noopener noreferrer");
    link.append(document.createTextNode(label));
    link.append(el("span", "evidence__arrow", "↗"));
    return link;
  }

  function buildGitHubBlock(snapshot) {
    if (!snapshot || typeof snapshot !== "object") return null;

    const repositories = Array.isArray(snapshot.repositories)
      ? snapshot.repositories.filter((repo) => repo && typeof repo === "object")
      : [];
    const languages = languageWeights(snapshot, repositories);
    const url = safeUrl(snapshot.url);
    const login = typeof snapshot.login === "string" ? snapshot.login.trim() : "";

    // Sin repos, sin lenguajes y sin enlace no hay nada que contar: no se muestra.
    if (!repositories.length && !languages.length && !url) return null;

    const block = el("section", "evidence evidence--github");
    block.setAttribute("aria-labelledby", "evidence-github-title");

    const head = el("div", "evidence__head");
    const titles = el("div", "evidence__titles");
    const title = el("h4", "evidence__title", "GitHub");
    title.id = "evidence-github-title";
    titles.append(title);

    const meta = [];
    if (login) meta.push(`@${login}`);
    if (repositories.length) meta.push(plural(repositories.length, "repositorio público", "repositorios públicos"));
    if (meta.length) titles.append(el("p", "evidence__meta", meta.join(" · ")));
    head.append(titles);
    if (url) head.append(externalLink("evidence__link", "Ver GitHub", url));
    block.append(head);

    if (languages.length) {
      block.append(el("p", "evidence__caption", "Lenguajes por peso"));
      const list = el("ul", "lang-list");
      languages.slice(0, 5).forEach((language) => {
        const item = el("li", "lang");
        const row = el("div", "lang__row");
        row.append(el("span", "lang__name", language.name));
        row.append(el("span", "lang__pct", `${language.pct}%`));
        const bar = el("div", "lang__bar");
        bar.setAttribute("role", "presentation");
        const fill = el("span", "lang__fill");
        fill.style.setProperty("--pct", `${language.pct}%`);
        bar.append(fill);
        item.append(row, bar);
        list.append(item);
      });
      block.append(list);
    }

    const top = topRepositories(repositories);
    if (top.length) {
      block.append(el("p", "evidence__caption", "Repositorios más relevantes"));
      const list = el("ul", "repo-list");
      top.forEach((repo) => list.append(buildRepoItem(repo)));
      block.append(list);
    }

    const stamp = formatDate(snapshot.fetchedAt);
    if (stamp !== EMPTY) block.append(el("p", "evidence__stamp", `Snapshot: ${stamp}`));

    return block;
  }

  /** Pesos de lenguaje: usa el mapa del snapshot o, si falta, cuenta repos. */
  function languageWeights(snapshot, repositories) {
    const counts = new Map();

    const add = (name, weight) => {
      if (typeof name !== "string" || !name.trim()) return;
      const value = Number(weight);
      if (!Number.isFinite(value) || value <= 0) return;
      const key = name.trim();
      counts.set(key, (counts.get(key) || 0) + value);
    };

    const declared = snapshot.languages;
    if (declared && typeof declared === "object" && !Array.isArray(declared)) {
      Object.keys(declared).forEach((key) => add(key, declared[key]));
    }

    // Sin mapa de pesos: se cuenta en cuántos repos aparece cada lenguaje.
    if (!counts.size) {
      repositories.forEach((repo) => {
        (Array.isArray(repo.languages) ? repo.languages : []).forEach((lang) => add(lang, 1));
      });
    }

    const total = Array.from(counts.values()).reduce((sum, value) => sum + value, 0);
    if (!total) return [];

    return Array.from(counts.entries())
      .map(([name, weight]) => ({ name, pct: Math.round((weight / total) * 100) }))
      .filter((language) => language.pct > 0)
      .sort((a, b) => b.pct - a.pct || a.name.localeCompare(b.name, "es"));
  }

  /** Hasta 5 repos: primero los propios y, dentro de cada grupo, más estrellas y más recientes. */
  function topRepositories(repositories) {
    const rank = repositories.map((repo) => ({
      repo,
      stars: Number.isFinite(Number(repo.stars)) ? Number(repo.stars) : 0,
      fork: repo.isFork === true,
      pushed: repo.pushedAt ? Date.parse(repo.pushedAt) || 0 : 0
    }));

    rank.sort((a, b) => {
      if (a.fork !== b.fork) return a.fork ? 1 : -1;
      if (b.stars !== a.stars) return b.stars - a.stars;
      return b.pushed - a.pushed;
    });

    return rank.slice(0, 5).map((entry) => entry.repo);
  }

  function buildRepoItem(repo) {
    const item = el("li", "repo");
    const name = text(repo.name, "repositorio");
    const url = safeUrl(repo.url);

    if (url) {
      const link = externalLink("repo__name", name, url);
      link.setAttribute("aria-label", `${name} en GitHub (se abre en una pestaña nueva)`);
      item.append(link);
    } else {
      item.append(el("span", "repo__name", name));
    }

    const stars = Number(repo.stars);
    if (Number.isFinite(stars)) {
      const starsNode = el("span", "repo__stars", `★ ${new Intl.NumberFormat("es-AR").format(stars)}`);
      starsNode.setAttribute("aria-label", plural(stars, "estrella", "estrellas"));
      item.append(starsNode);
    }

    const description = typeof repo.description === "string" ? repo.description.replace(/\s+/g, " ").trim() : "";
    if (description) {
      const clipped = description.length > 120 ? `${description.slice(0, 117).trimEnd()}…` : description;
      item.append(el("p", "repo__desc", clipped));
    }

    return item;
  }

  function buildLinkedInBlock(snapshot) {
    if (!snapshot || typeof snapshot !== "object") return null;

    const url = safeUrl(snapshot.url);
    const headline = typeof snapshot.headline === "string" ? snapshot.headline.trim() : "";
    const skills = Array.isArray(snapshot.skills)
      ? Array.from(new Set(snapshot.skills.filter((s) => typeof s === "string" && s.trim()).map((s) => s.trim())))
      : [];

    // Sin enlace, sin headline y sin skills no hay nada que mostrar.
    if (!url && !headline && !skills.length) return null;

    const block = el("section", "evidence evidence--linkedin");
    block.setAttribute("aria-labelledby", "evidence-linkedin-title");

    const head = el("div", "evidence__head");
    const titles = el("div", "evidence__titles");
    const title = el("h4", "evidence__title", "LinkedIn");
    title.id = "evidence-linkedin-title";
    titles.append(title);
    if (headline) titles.append(el("p", "evidence__meta", headline));
    head.append(titles);
    if (url) head.append(externalLink("evidence__link", "Ver LinkedIn", url));
    block.append(head);

    if (skills.length) {
      block.append(el("p", "evidence__caption", "Skills declaradas"));
      const list = el("div", "pill-list");
      skills.slice(0, 12).forEach((skill) => list.append(el("span", "pill pill--accent", skill)));
      if (skills.length > 12) list.append(el("span", "pill", `+${skills.length - 12}`));
      block.append(list);
    }

    const stamp = formatDate(snapshot.updatedAt);
    if (stamp !== EMPTY) block.append(el("p", "evidence__stamp", `Snapshot: ${stamp}`));

    return block;
  }

  function countSkills(profile) {
    if (!Array.isArray(profile.skillGroups)) return 0;
    const set = new Set();
    profile.skillGroups.forEach((group) => {
      (Array.isArray(group?.items) ? group.items : []).forEach((item) => {
        if (typeof item === "string" && item.trim()) set.add(item.trim().toLowerCase());
      });
    });
    return set.size;
  }

  function buildMetric(value, label) {
    const box = el("div", "metric");
    box.append(el("span", "metric__value", value));
    box.append(el("span", "metric__label", label));
    return box;
  }

  /* -------------------------------------------------- sección 5: reporte */

  function bindReportButtons() {
    document.querySelectorAll("[data-format]").forEach((button) => {
      button.addEventListener("click", () => generateReport(button.dataset.format, button));
    });
  }

  async function generateReport(format, button) {
    if (!format) return;

    const originalLabel = button.querySelector(".btn__label")?.textContent || "Generar";
    button.setAttribute("aria-busy", "true");
    button.disabled = true;

    const box = dom["report-result"];
    if (box) {
      box.replaceChildren();
      box.append(el("p", "report__hint", `Generando reporte ${format.toUpperCase()}…`));
    }

    try {
      const response = await fetch(API.report, {
        method: "POST",
        headers: { "Content-Type": "application/json", Accept: "application/json" },
        body: JSON.stringify({
          format,
          minScore: state.minScore,
          maxResults: state.maxResults
        })
      });

      if (response.status === 409) {
        throw new Error("Falta el perfil del candidato: sin perfil no se puede generar el reporte.");
      }
      if (!response.ok) {
        throw new Error(await parseError(response));
      }

      const payload = await response.json();
      const url = safeUrl(payload?.url);
      if (!url) throw new Error("El servidor no devolvió una URL de descarga válida.");

      renderReportResult(payload.file, url, format);
    } catch (error) {
      if (box) {
        box.replaceChildren();
        const alert = el("div", "alert");
        alert.removeAttribute("hidden");
        alert.append(el("p", "alert__title", `No se pudo generar el reporte ${format.toUpperCase()}`));
        alert.append(el("p", "alert__body", error.message || String(error)));
        box.append(alert);
      }
    } finally {
      button.removeAttribute("aria-busy");
      button.disabled = false;
      const label = button.querySelector(".btn__label");
      if (label) label.textContent = originalLabel;
    }
  }

  function renderReportResult(file, url, format) {
    const box = dom["report-result"];
    if (!box) return;

    box.replaceChildren();
    const card = el("div", "report__card");
    card.append(el("p", "report__card-title", `Reporte ${String(format).toUpperCase()} listo`));
    card.append(el("p", "report__file", text(file, EMPTY)));

    // Descarga con click programático: no abrimos pestaña nueva para un archivo.
    const link = el("a", "report__link", "Descargar");
    link.setAttribute("href", url);
    link.setAttribute("rel", "noopener noreferrer");
    link.setAttribute("download", "");
    card.append(link);

    box.append(card);
    if (dom["stat-report"] && dom["stat-report"].textContent === EMPTY) {
      dom["stat-report"].textContent = formatDate(new Date().toISOString());
    }
  }

  /* ------------------------------------------- reveal / topbar / scrollspy */

  function setupReveal() {
    const nodes = Array.from(document.querySelectorAll(".reveal"));
    const reduced = window.matchMedia("(prefers-reduced-motion: reduce)").matches;

    const revealAll = () => nodes.forEach((node) => node.classList.add("is-visible"));

    if (reduced || !("IntersectionObserver" in window)) {
      revealAll();
      return;
    }

    const observer = new IntersectionObserver((entries) => {
      entries.forEach((entry) => {
        if (entry.isIntersecting) {
          entry.target.classList.add("is-visible");
          observer.unobserve(entry.target);
        }
      });
    }, { threshold: 0.12, rootMargin: "0px 0px -8% 0px" });

    nodes.forEach((node) => observer.observe(node));

    // Red de seguridad: si el observer no dispara (impresión, captura full-page,
    // navegador raro), el contenido igual queda visible. Nunca dejamos texto oculto.
    const ensureVisible = () => {
      if (nodes.every((node) => node.classList.contains("is-visible"))) return;
      const pending = nodes.filter((node) => !node.classList.contains("is-visible"));
      const anyOffscreen = pending.some((node) => {
        const rect = node.getBoundingClientRect();
        return rect.top < window.innerHeight && rect.bottom > 0;
      });
      if (!anyOffscreen) return;
      pending.forEach((node) => {
        const rect = node.getBoundingClientRect();
        if (rect.top < window.innerHeight && rect.bottom > 0) node.classList.add("is-visible");
      });
    };

    window.addEventListener("scroll", ensureVisible, { passive: true });
    window.addEventListener("beforeprint", revealAll);
    document.addEventListener("visibilitychange", () => {
      if (!document.hidden) ensureVisible();
    });
    window.setTimeout(revealAll, 4000);
    ensureVisible();
  }

  function setupTopbar() {
    const bar = dom.topbar;
    if (!bar) return;
    let ticking = false;

    const onScroll = () => {
      if (ticking) return;
      ticking = true;
      window.requestAnimationFrame(() => {
        bar.classList.toggle("is-stuck", window.scrollY > 12);
        ticking = false;
      });
    };

    window.addEventListener("scroll", onScroll, { passive: true });
    onScroll();
  }

  function setupScrollSpy() {
    const links = Array.from(document.querySelectorAll(".nav a[href^='#']"));
    if (!links.length || !("IntersectionObserver" in window)) return;

    const sections = links
      .map((link) => document.querySelector(link.getAttribute("href")))
      .filter(Boolean);

    const observer = new IntersectionObserver((entries) => {
      entries.forEach((entry) => {
        if (!entry.isIntersecting) return;
        const id = `#${entry.target.id}`;
        links.forEach((link) => link.classList.toggle("is-active", link.getAttribute("href") === id));
      });
    }, { threshold: 0.25, rootMargin: "-20% 0px -55% 0px" });

    sections.forEach((section) => observer.observe(section));
  }
})();
