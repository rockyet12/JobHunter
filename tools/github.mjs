#!/usr/bin/env node
// Actividad de GitHub: lee la API pública y emite data/github.json con el contrato
// GitHubSnapshot de src/JobHunter.Domain/ProfileEvidence.cs (camelCase, tal cual).
//
// Uso:
//   node tools/github.mjs
//   node tools/github.mjs --login=rockyet12
//   node tools/github.mjs --out=/ruta/github.json --sin-lenguajes
//
// Sin dependencias externas (fetch nativo de Node >= 22). Token opcional en GITHUB_TOKEN/GH_TOKEN
// (o `gh auth token` si el CLI está instalado): sólo sube el límite de peticiones, no cambia los
// datos. Nada inventado: lo que la API no devuelve queda null o [].

import { execFileSync } from "node:child_process";
import { existsSync, mkdirSync, writeFileSync } from "node:fs";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";

const SCRIPT_DIR = dirname(fileURLToPath(import.meta.url));
const SOLUTION_FILE = "JobHunter.slnx";
const DATA_DIR_ENV = "JOBHUNTER_DATA_DIR";

const DEFAULT_LOGIN = "rockyet12";
const DEFAULT_URL = (login) => `https://github.com/${login}`;
const API_BASE = "https://api.github.com";
const API_VERSION = "2022-11-28";
const USER_AGENT = "JobHunter/1.0 (portfolio job radar)";
const TIMEOUT_MS = 20_000;
const REPOS_PER_PAGE = 100;
const MAX_PAGES = 5;
const LANGUAGE_CONCURRENCY = 4;

// ---------------------------------------------------------------- argumentos

function parseArgs(argv) {
  const parsed = {
    login: process.env.GITHUB_LOGIN?.trim() || DEFAULT_LOGIN,
    out: null,
    token: null,
    languages: true,
    help: false,
  };

  for (const arg of argv) {
    if (arg === "-h" || arg === "--help") parsed.help = true;
    else if (arg.startsWith("--login=")) parsed.login = arg.slice("--login=".length).trim();
    else if (arg.startsWith("--out=")) parsed.out = arg.slice("--out=".length);
    else if (arg.startsWith("--token=")) parsed.token = arg.slice("--token=".length).trim();
    else if (arg === "--sin-lenguajes" || arg === "--no-languages") parsed.languages = false;
    else throw new Error(`Argumento desconocido: ${arg}`);
  }

  if (!parsed.login) throw new Error("El login no puede quedar vacío (--login=usuario).");
  return parsed;
}

const USAGE = `Actividad de GitHub de JobHunter

Uso:
  node tools/github.mjs [--login=usuario] [--out=ruta/github.json] [--token=xxx] [--sin-lenguajes]

Por defecto lee el usuario "${DEFAULT_LOGIN}" y escribe <repo>/data/github.json.
La carpeta de datos se puede forzar con la variable de entorno ${DATA_DIR_ENV}.
Token opcional: GITHUB_TOKEN (o \`gh auth token\`); sin token funciona igual, con menos cupo.`;

// ---------------------------------------------------------------- rutas

function findRepoRoot(startDir) {
  let current = resolve(startDir);
  for (;;) {
    if (existsSync(join(current, SOLUTION_FILE))) return current;
    const parent = dirname(current);
    if (parent === current) return null;
    current = parent;
  }
}

function resolveDataDir() {
  const fromEnv = process.env[DATA_DIR_ENV];
  if (fromEnv && fromEnv.trim().length > 0) return resolve(fromEnv.trim());

  const root = findRepoRoot(SCRIPT_DIR) ?? findRepoRoot(process.cwd());
  if (root) return join(root, "data");

  return join(SCRIPT_DIR, "..", "data");
}

// ---------------------------------------------------------------- token

/** Token opcional: env primero y, si no, el del CLI de gh. Sin token se sigue trabajando. */
function resolveToken(explicit) {
  if (explicit) return { token: explicit, origin: "argumento" };
  for (const name of ["GITHUB_TOKEN", "GH_TOKEN"]) {
    const value = process.env[name]?.trim();
    if (value) return { token: value, origin: name };
  }

  try {
    const output = execFileSync("gh", ["auth", "token"], {
      encoding: "utf8",
      stdio: ["ignore", "pipe", "ignore"],
      timeout: 5_000,
    }).trim();
    if (output) return { token: output, origin: "gh auth token" };
  } catch {
    // gh no está instalado o no hay sesión: se sigue sin token.
  }

  return { token: null, origin: null };
}

// ---------------------------------------------------------------- HTTP

function headers(token) {
  const base = {
    Accept: "application/vnd.github+json",
    "X-GitHub-Api-Version": API_VERSION,
    "User-Agent": USER_AGENT,
  };
  if (token) base.Authorization = `Bearer ${token}`;
  return base;
}

/** GET JSON con un reintento ante error de red o 5xx. Devuelve { data, headers }. */
async function getJson(url, token, attempt = 1) {
  let response;
  try {
    response = await fetch(url, {
      headers: headers(token),
      signal: AbortSignal.timeout(TIMEOUT_MS),
    });
  } catch (error) {
    if (attempt < 2) return getJson(url, token, attempt + 1);
    throw new Error(`No se pudo conectar con ${url}: ${error?.message ?? error}`);
  }

  if (!response.ok) {
    const retryable = response.status >= 500 || response.status === 429;
    if (retryable && attempt < 2) return getJson(url, token, attempt + 1);

    const detail = response.status === 403 || response.status === 429
      ? "límite de peticiones alcanzado (probá con GITHUB_TOKEN)"
      : response.statusText || "sin detalle";
    throw new Error(`GitHub respondió ${response.status} en ${url}: ${detail}`);
  }

  return { data: await response.json(), headers: response.headers };
}

// ---------------------------------------------------------------- concurrencia

/** Ejecuta worker sobre cada item con un tope de promesas en vuelo. */
async function mapLimit(items, limit, worker) {
  const results = new Array(items.length);
  let next = 0;

  const runners = Array.from({ length: Math.min(limit, items.length) }, async () => {
    for (;;) {
      const index = next++;
      if (index >= items.length) return;
      results[index] = await worker(items[index], index);
    }
  });

  await Promise.all(runners);
  return results;
}

// ---------------------------------------------------------------- GitHub

/** Página los repositorios del usuario (más nuevos primero) hasta el tope de páginas. */
async function fetchRepositories(login, token) {
  const all = [];
  for (let page = 1; page <= MAX_PAGES; page += 1) {
    const url = `${API_BASE}/users/${encodeURIComponent(login)}/repos?per_page=${REPOS_PER_PAGE}&sort=pushed&page=${page}`;
    const { data } = await getJson(url, token);
    if (!Array.isArray(data) || data.length === 0) break;
    all.push(...data);
    if (data.length < REPOS_PER_PAGE) break;
  }
  return all;
}

/** Lenguajes de un repo (bytes por lenguaje). Un fallo aislado no rompe la corrida. */
async function fetchLanguages(login, repoName, token) {
  const url = `${API_BASE}/repos/${encodeURIComponent(login)}/${encodeURIComponent(repoName)}/languages`;
  try {
    const { data } = await getJson(url, token);
    return data && typeof data === "object" ? data : {};
  } catch {
    return null;
  }
}

/** ISO de GitHub -> string ISO o null. Nunca se inventa una fecha. */
function isoOrNull(value) {
  if (typeof value !== "string" || value.trim().length === 0) return null;
  const parsed = new Date(value);
  return Number.isNaN(parsed.getTime()) ? null : parsed.toISOString();
}

// ---------------------------------------------------------------- construcción

function buildSnapshot(login, url, rawRepos, languageMap) {
  const repositories = rawRepos
    .filter((repo) => repo && typeof repo.name === "string" && repo.name.trim().length > 0)
    .map((repo) => {
      const bytes = languageMap.get(repo.name) ?? null;
      const languages = bytes
        ? Object.entries(bytes)
            .sort((a, b) => b[1] - a[1] || a[0].localeCompare(b[0]))
            .map(([name]) => name)
        : [];

      return {
        name: repo.name.trim(),
        url: typeof repo.html_url === "string" ? repo.html_url : `https://github.com/${login}/${repo.name}`,
        description: typeof repo.description === "string" && repo.description.trim().length > 0
          ? repo.description.trim()
          : null,
        languages,
        stars: Number.isFinite(repo.stargazers_count) ? repo.stargazers_count : 0,
        isFork: repo.fork === true,
        pushedAt: isoOrNull(repo.pushed_at),
      };
    })
    .sort((a, b) => {
      const left = a.pushedAt ? Date.parse(a.pushedAt) : 0;
      const right = b.pushedAt ? Date.parse(b.pushedAt) : 0;
      return right - left || a.name.localeCompare(b.name);
    });

  // Totales por lenguaje: se suman los bytes que devolvió GitHub para cada repo.
  const totals = new Map();
  for (const bytes of languageMap.values()) {
    for (const [name, value] of Object.entries(bytes)) {
      if (!Number.isFinite(value) || value <= 0) continue;
      totals.set(name, (totals.get(name) ?? 0) + value);
    }
  }
  const languages = Object.fromEntries(
    [...totals.entries()].sort((a, b) => b[1] - a[1] || a[0].localeCompare(b[0])),
  );

  return {
    login,
    url,
    repositories,
    languages,
    fetchedAt: new Date().toISOString(),
  };
}

// ---------------------------------------------------------------- main

async function main() {
  const args = parseArgs(process.argv.slice(2));
  if (args.help) {
    console.log(USAGE);
    return;
  }

  const login = args.login;
  const userUrl = DEFAULT_URL(login);
  const { token, origin } = resolveToken(args.token);

  console.log(`GitHub · leyendo la API pública de "${login}"${token ? ` (con token de ${origin})` : " (sin token)"}`);

  // 1) Usuario: confirma que el login existe y da la URL canónica.
  const { data: user } = await getJson(`${API_BASE}/users/${encodeURIComponent(login)}`, token);
  const resolvedLogin = typeof user?.login === "string" && user.login.trim() ? user.login.trim() : login;
  const resolvedUrl = typeof user?.html_url === "string" && user.html_url.trim() ? user.html_url.trim() : userUrl;

  // 2) Repositorios.
  const rawRepos = await fetchRepositories(resolvedLogin, token);
  console.log(`GitHub · ${rawRepos.length} repositorios devueltos por la API`);

  // 3) Lenguajes sólo de los repos propios (los forks no son trabajo del candidato).
  const languageMap = new Map();
  if (args.languages) {
    const own = rawRepos.filter((repo) => repo && repo.fork !== true && typeof repo.name === "string");
    let failed = 0;
    const answers = await mapLimit(own, LANGUAGE_CONCURRENCY, async (repo) => {
      const bytes = await fetchLanguages(resolvedLogin, repo.name, token);
      if (bytes === null) failed += 1;
      return [repo.name, bytes];
    });

    for (const [name, bytes] of answers) {
      if (bytes) languageMap.set(name, bytes);
    }

    console.log(
      `GitHub · lenguajes consultados en ${own.length} repos propios` +
        (failed > 0 ? ` (${failed} sin respuesta, quedan sin lenguajes)` : ""),
    );
  }

  const snapshot = buildSnapshot(resolvedLogin, resolvedUrl, rawRepos, languageMap);

  const outputPath = args.out ? resolve(args.out) : join(resolveDataDir(), "github.json");
  mkdirSync(dirname(outputPath), { recursive: true });
  writeFileSync(outputPath, `${JSON.stringify(snapshot, null, 2)}\n`, "utf8");

  // 4) Resumen en español.
  const topLanguages = Object.entries(snapshot.languages).slice(0, 5);
  const forked = snapshot.repositories.filter((repo) => repo.isFork).length;
  const withLanguages = snapshot.repositories.filter((repo) => repo.languages.length > 0).length;

  console.log(`GitHub · ${snapshot.login} · ${snapshot.repositories.length} repos (${forked} forks, ${withLanguages} con lenguajes) · ${snapshot.url}`);
  console.log(
    topLanguages.length > 0
      ? `Lenguajes top: ${topLanguages.map(([name, bytes]) => `${name} (${Math.round(bytes / 1024)} KB)`).join(", ")}`
      : "Lenguajes top: sin datos de lenguajes",
  );
  console.log(`OK · ${outputPath}`);
}

main().catch((error) => {
  console.error(`Error: ${error?.message ?? error}`);
  process.exitCode = 1;
});
