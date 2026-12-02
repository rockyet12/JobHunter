#!/usr/bin/env node
// Extractor de perfil: lee ~/portfolio/src/lib/content.ts y emite data/profile.json
// como CandidateProfile serializado en camelCase (contrato de src/JobHunter.Domain/CandidateProfile.cs).
//
// Uso:
//   node tools/profile.mjs
//   node tools/profile.mjs /ruta/a/content.ts
//   node tools/profile.mjs --source=/ruta/a/content.ts --out=/ruta/a/profile.json
//
// Requiere Node >= 22.6 (type stripping nativo para .ts). Sin dependencias externas.

import { existsSync, mkdirSync, writeFileSync } from "node:fs";
import { homedir } from "node:os";
import { dirname, isAbsolute, join, resolve } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";

const SCRIPT_DIR = dirname(fileURLToPath(import.meta.url));
const SOLUTION_FILE = "JobHunter.slnx";
const DATA_DIR_ENV = "JOBHUNTER_DATA_DIR";
const DEFAULT_SOURCE = join(homedir(), "portfolio", "src", "lib", "content.ts");

const LANG = "es";

// ---------------------------------------------------------------- argumentos

function parseArgs(argv) {
  const parsed = { source: null, out: null, help: false };
  const positional = [];
  for (const arg of argv) {
    if (arg === "-h" || arg === "--help") parsed.help = true;
    else if (arg.startsWith("--source=")) parsed.source = arg.slice("--source=".length);
    else if (arg.startsWith("--out=")) parsed.out = arg.slice("--out=".length);
    else if (arg.startsWith("-")) throw new Error(`Argumento desconocido: ${arg}`);
    else positional.push(arg);
  }
  if (!parsed.source && positional.length > 0) parsed.source = positional[0];
  if (positional.length > 1) throw new Error(`Sobra un argumento: ${positional[1]}`);
  return parsed;
}

const USAGE = `Extractor de perfil de JobHunter

Uso:
  node tools/profile.mjs [ruta/content.ts] [--source=ruta] [--out=ruta/profile.json]

Sin argumentos lee ${DEFAULT_SOURCE} y escribe <repo>/data/profile.json.
La carpeta de datos se puede forzar con la variable de entorno ${DATA_DIR_ENV}.`;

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

// ---------------------------------------------------------------- helpers de contenido

/** Toma el texto en español de un campo L ({ es, en }) o devuelve el string tal cual. */
function pick(value, lang = LANG) {
  if (value === null || value === undefined) return "";
  if (typeof value === "string") return value.trim();
  if (typeof value === "object") {
    const direct = value[lang];
    if (typeof direct === "string") return direct.trim();
    for (const candidate of Object.values(value)) {
      if (typeof candidate === "string") return candidate.trim();
    }
  }
  return "";
}

function pickList(values, lang = LANG) {
  if (!Array.isArray(values)) return [];
  return values.map((value) => pick(value, lang)).filter((text) => text.length > 0);
}

function dedupe(values) {
  const seen = new Set();
  const result = [];
  for (const value of values) {
    const key = value.toLowerCase();
    if (!key || seen.has(key)) continue;
    seen.add(key);
    result.push(value);
  }
  return result;
}

// ---------------------------------------------------------------- derivaciones

/** Años de experiencia: se leen de about.facts ("6+ años" -> 6) y, si no hay dato, del período más antiguo. */
function deriveYearsExperience(about, experience) {
  for (const fact of about?.facts ?? []) {
    const text = `${pick(fact?.value)} ${pick(fact?.value, "en")}`;
    const match = text.match(/(\d{1,2})\s*\+?\s*(?:años|anos|years)/i);
    if (match) {
      const years = Number.parseInt(match[1], 10);
      if (Number.isFinite(years) && years >= 0 && years < 60) return years;
    }
  }

  const years = [];
  for (const entry of experience ?? []) {
    const text = `${pick(entry?.period)} ${pick(entry?.period, "en")}`;
    for (const found of text.matchAll(/(\d{4})/g)) years.push(Number.parseInt(found[1], 10));
  }
  if (years.length > 0) {
    const first = Math.min(...years);
    const current = new Date().getFullYear();
    if (first > 1980 && first <= current) return current - first;
  }
  return 0;
}

/** Títulos preferidos: roles del CV + combinaciones derivadas de about (nunca hardcodeados). */
function derivePreferredTitles(experience, about) {
  const titles = [];
  for (const entry of experience ?? []) {
    titles.push(pick(entry?.role), pick(entry?.role, "en"));
  }

  const aboutText = [
    pick(about?.lead),
    pick(about?.body),
    pick(about?.lead, "en"),
    pick(about?.body, "en"),
    ...(about?.facts ?? []).map((fact) => pick(fact?.value)),
  ].join(" ");

  const has = (pattern) => pattern.test(aboutText);
  if (has(/full\s*stack/i)) titles.push("Full Stack Developer", "Desarrollador Full Stack");
  if (has(/\.net\b/i)) titles.push(".NET Developer", "Desarrollador .NET");
  if (has(/react/i)) titles.push("React Developer");
  if (has(/backend|back-end/i)) titles.push("Backend Developer");
  if (has(/c#/i)) titles.push("C# Developer");
  if (has(/software|aplicacion(es)?|applications?/i)) titles.push("Software Engineer");
  if (has(/docente|teacher/i)) titles.push("Docente Técnico", "Technical Teacher");

  return dedupe(titles.filter((title) => title.length > 0));
}

/** Zona horaria y offset GMT a partir de la disponibilidad declarada. */
function deriveOffset(availability) {
  const values = (availability?.items ?? []).map((item) => `${pick(item?.value)} ${pick(item?.value, "en")}`);
  for (const value of values) {
    const match = value.match(/GMT\s*([+-])\s*(\d{1,2})(?::?(\d{2}))?/i);
    if (match) {
      const sign = match[1] === "-" ? -1 : 1;
      const hours = Number.parseInt(match[2], 10);
      const minutes = match[3] ? Number.parseInt(match[3], 10) : 0;
      if (Number.isFinite(hours) && hours <= 14) return sign * (hours * 60 + minutes);
    }
  }
  return -180;
}

function mapSkillGroups(skills, softSkills) {
  const groups = [];
  for (const group of skills ?? []) {
    const items = Array.isArray(group?.items)
      ? group.items.map((item) => String(item).trim()).filter((item) => item.length > 0)
      : [];
    if (items.length === 0) continue;
    groups.push({ title: pick(group?.title), items });
  }

  const soft = pickList(softSkills);
  if (soft.length > 0) groups.push({ title: "Habilidades blandas", items: soft });
  return groups;
}

function mapProjects(projects, otherProjects) {
  const mapped = [];
  for (const project of projects ?? []) {
    const name = String(project?.name ?? "").trim();
    if (!name) continue;
    mapped.push({
      name,
      tagline: pick(project?.tagline) || pick(project?.summary),
      stack: Array.isArray(project?.stack) ? project.stack.map((item) => String(item).trim()) : [],
      highlights: pickList(project?.highlights),
    });
  }
  for (const project of otherProjects ?? []) {
    const name = String(project?.name ?? "").trim();
    if (!name) continue;
    mapped.push({
      name,
      tagline: pick(project?.description),
      stack: Array.isArray(project?.stack) ? project.stack.map((item) => String(item).trim()) : [],
      highlights: [],
    });
  }
  return mapped;
}

function mapAvailability(availability) {
  const items = [];
  for (const item of availability?.items ?? []) {
    const label = pick(item?.label);
    const value = pick(item?.value);
    if (label && value) items.push({ label, value });
  }
  return items;
}

function mapLanguages(languages) {
  return (languages ?? [])
    .map((language) => {
      const name = pick(language?.name);
      const level = pick(language?.level);
      if (!name) return "";
      return level ? `${name} (${level})` : name;
    })
    .filter((entry) => entry.length > 0);
}

// ---------------------------------------------------------------- perfil

function buildProfile(content) {
  const { profile, skills, projects, otherProjects, languages, availability, about, experience, softSkills } = content;

  if (!profile || typeof profile !== "object") {
    throw new Error("El archivo fuente no exporta `profile`.");
  }

  const headline = pick(profile.role);
  const location = pick(profile.location);

  return {
    name: String(profile.name ?? "").trim(),
    headline,
    location,
    timeZoneId: "America/Argentina/Buenos_Aires",
    utcOffsetMinutes: deriveOffset(availability),
    yearsExperience: deriveYearsExperience(about, experience),
    skillGroups: mapSkillGroups(skills, softSkills),
    projects: mapProjects(projects, otherProjects),
    preferredTitles: derivePreferredTitles(experience, about),
    availability: mapAvailability(availability),
    languages: mapLanguages(languages),
  };
}

// ---------------------------------------------------------------- main

async function main() {
  const args = parseArgs(process.argv.slice(2));
  if (args.help) {
    console.log(USAGE);
    return;
  }

  const sourcePath = args.source ? resolve(args.source) : DEFAULT_SOURCE;
  if (!existsSync(sourcePath)) {
    console.error(`Error: no existe el archivo fuente del perfil: ${sourcePath}`);
    console.error(`Pasá la ruta como argumento: node tools/profile.mjs /ruta/a/content.ts`);
    process.exitCode = 1;
    return;
  }

  let content;
  try {
    content = await import(pathToFileURL(sourcePath).href);
  } catch (error) {
    console.error(`Error: no se pudo importar ${sourcePath}: ${error?.message ?? error}`);
    process.exitCode = 1;
    return;
  }

  const candidateProfile = buildProfile(content);
  const skillCount = candidateProfile.skillGroups.reduce((total, group) => total + group.items.length, 0);

  const outputPath = args.out
    ? resolve(args.out)
    : join(resolveDataDir(), "profile.json");

  mkdirSync(dirname(outputPath), { recursive: true });
  writeFileSync(outputPath, `${JSON.stringify(candidateProfile, null, 2)}\n`, "utf8");

  const relative = isAbsolute(outputPath) ? outputPath : outputPath;
  console.log(`Perfil extraído desde ${sourcePath}`);
  console.log(
    `OK · ${relative} · ${candidateProfile.name} · ${skillCount} skills en ${candidateProfile.skillGroups.length} grupos · ` +
      `${candidateProfile.projects.length} proyectos · ${candidateProfile.preferredTitles.length} títulos · ` +
      `${candidateProfile.yearsExperience} años`,
  );
}

main().catch((error) => {
  console.error(`Error: ${error?.message ?? error}`);
  process.exitCode = 1;
});
