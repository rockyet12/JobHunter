#!/usr/bin/env node
// Perfil de LinkedIn: NO se scrapea (viola los ToS). Lee un export local del candidato
// (Settings > Data privacy > Get a copy of your data) y emite data/linkedin.json con el
// contrato LinkedInSnapshot de src/JobHunter.Domain/ProfileEvidence.cs.
//
// Uso:
//   node tools/linkedin.mjs
//   node tools/linkedin.mjs --from=/ruta/al/export        (carpeta o .zip)
//   node tools/linkedin.mjs --out=/ruta/linkedin.json --url=https://www.linkedin.com/in/usuario
//
// Por defecto lee <repo>/data/linkedin-export/ y busca Skills.csv, Positions.csv y Profile.csv.
// Sin dependencias externas. Nada inventado: lo que el export no trae queda null o [].

import { execFileSync } from "node:child_process";
import {
  existsSync,
  mkdirSync,
  mkdtempSync,
  readdirSync,
  readFileSync,
  rmSync,
  statSync,
  writeFileSync,
} from "node:fs";
import { tmpdir } from "node:os";
import { basename, dirname, extname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";

const SCRIPT_DIR = dirname(fileURLToPath(import.meta.url));
const SOLUTION_FILE = "JobHunter.slnx";
const DATA_DIR_ENV = "JOBHUNTER_DATA_DIR";

const EXPORT_FOLDER = "linkedin-export";
const DEFAULT_URL = "https://www.linkedin.com/in/roque-rivas-777-rg";

// Nombres que usa el export oficial (y sus variantes en español).
const SKILLS_FILES = ["skills.csv"];
const POSITIONS_FILES = ["positions.csv"];
const PROFILE_FILES = ["profile.csv"];

// ---------------------------------------------------------------- argumentos

function parseArgs(argv) {
  const parsed = { from: null, out: null, url: null, help: false };

  for (const arg of argv) {
    if (arg === "-h" || arg === "--help") parsed.help = true;
    else if (arg.startsWith("--from=")) parsed.from = arg.slice("--from=".length);
    else if (arg.startsWith("--out=")) parsed.out = arg.slice("--out=".length);
    else if (arg.startsWith("--url=")) parsed.url = arg.slice("--url=".length).trim();
    else throw new Error(`Argumento desconocido: ${arg}`);
  }

  return parsed;
}

const USAGE = `Perfil de LinkedIn de JobHunter (sin scraping: usa tu export oficial)

Uso:
  node tools/linkedin.mjs [--from=ruta|zip] [--out=ruta/linkedin.json] [--url=https://www.linkedin.com/in/usuario]

Cómo bajar el export:
  1. Entrá a LinkedIn > Settings (Configuración y privacidad) > Data privacy > Get a copy of your data.
  2. Elegí "Want something in particular?" y marcá Skills y Positions (o pedí el archivo completo).
  3. LinkedIn te manda un .zip por mail: descomprimilo y copiá los CSV a <repo>/data/${EXPORT_FOLDER}/
     (mínimo Skills.csv y Positions.csv; Profile.csv es opcional, aporta el headline).

Por defecto escribe <repo>/data/linkedin.json.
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

// ---------------------------------------------------------------- CSV

/**
 * Parser CSV mínimo pero correcto: soporta campos entre comillas, comillas escapadas ("")
 * y comas o saltos de línea dentro de las comillas. Devuelve filas (arrays de celdas).
 */
function parseCsv(text) {
  const rows = [];
  let row = [];
  let field = "";
  let quoted = false;
  let index = 0;
  const input = text.replace(/^\uFEFF/, ""); // BOM del export de LinkedIn

  while (index < input.length) {
    const char = input[index];

    if (quoted) {
      if (char === '"') {
        if (input[index + 1] === '"') {
          field += '"';
          index += 2;
          continue;
        }
        quoted = false;
        index += 1;
        continue;
      }
      field += char;
      index += 1;
      continue;
    }

    if (char === '"') {
      quoted = true;
      index += 1;
      continue;
    }
    if (char === ",") {
      row.push(field);
      field = "";
      index += 1;
      continue;
    }
    if (char === "\r") {
      index += 1;
      continue;
    }
    if (char === "\n") {
      row.push(field);
      rows.push(row);
      row = [];
      field = "";
      index += 1;
      continue;
    }

    field += char;
    index += 1;
  }

  // Última fila sin salto de línea final.
  if (field.length > 0 || row.length > 0) {
    row.push(field);
    rows.push(row);
  }

  return rows.filter((cells) => cells.some((cell) => cell.trim().length > 0));
}

/** Filas como objetos usando la primera línea como encabezado (nombres normalizados). */
function parseCsvRecords(text) {
  const rows = parseCsv(text);
  if (rows.length === 0) return [];

  const header = rows[0].map((name) => name.trim().toLowerCase());
  const records = [];

  for (const cells of rows.slice(1)) {
    const record = {};
    header.forEach((name, position) => {
      record[name] = (cells[position] ?? "").trim();
    });
    records.push(record);
  }

  return records;
}

// ---------------------------------------------------------------- lectura del export

/** Primer campo presente entre varios alias (los encabezados cambian según idioma/versión). */
function field(record, ...names) {
  for (const name of names) {
    const value = record[name];
    if (typeof value === "string" && value.trim().length > 0) return value.trim();
  }
  return null;
}

/** Busca un archivo por nombre (sin distinguir mayúsculas) en la carpeta y un nivel abajo. */
function findFile(root, candidates) {
  const queue = [{ dir: root, depth: 0 }];
  while (queue.length > 0) {
    const { dir, depth } = queue.shift();
    let entries;
    try {
      entries = readdirSync(dir, { withFileTypes: true });
    } catch {
      continue;
    }

    for (const entry of entries) {
      if (entry.isDirectory()) {
        if (depth < 2) queue.push({ dir: join(dir, entry.name), depth: depth + 1 });
        continue;
      }
      if (candidates.includes(entry.name.toLowerCase())) return join(dir, entry.name);
    }
  }
  return null;
}

/** Si el origen es un .zip, se descomprime con `unzip`; si no existe, se avisa con claridad. */
function prepareSource(from) {
  const source = resolve(from);
  if (!existsSync(source)) return { error: `No existe la ruta indicada: ${source}` };

  if (statSync(source).isDirectory()) return { directory: source };

  if (extname(source).toLowerCase() !== ".zip") {
    return { error: `La ruta no es una carpeta ni un .zip: ${source}` };
  }

  // Extracción a una carpeta temporal propia; se borra al terminar.
  const temp = mkdtempSync(join(tmpdir(), "jobhunter-linkedin-"));
  try {
    execFileSync("unzip", ["-o", "-q", source, "-d", temp], { stdio: ["ignore", "ignore", "pipe"] });
    return { directory: temp, cleanup: () => rmSync(temp, { recursive: true, force: true }) };
  } catch (error) {
    rmSync(temp, { recursive: true, force: true });
    const detail = error?.code === "ENOENT"
      ? "no está instalado el comando `unzip`"
      : `${error?.message ?? error}`;
    return {
      error:
        `No se pudo descomprimir ${basename(source)}: ${detail}. ` +
        `Descomprimí el .zip a mano y pasá la carpeta con --from=<carpeta>.`,
    };
  }
}

/** Fecha del export: la más reciente de los CSV leídos (dato real, no inventado). */
function latestModified(paths) {
  let latest = null;
  for (const path of paths) {
    try {
      const stat = statSync(path);
      if (!latest || stat.mtime > latest) latest = stat.mtime;
    } catch {
      // Si un archivo desapareció, se ignora.
    }
  }
  return latest ? latest.toISOString() : null;
}

// ---------------------------------------------------------------- construcción

function dedupeCaseInsensitive(values) {
  const seen = new Set();
  const result = [];
  for (const value of values) {
    const trimmed = `${value ?? ""}`.trim();
    if (trimmed.length === 0) continue;
    const key = trimmed.toLowerCase();
    if (seen.has(key)) continue;
    seen.add(key);
    result.push(trimmed);
  }
  return result;
}

/** "Title · Company (2022 - 2024)" — sin fechas si el export no las trae. */
function describePosition(record) {
  const title = field(record, "title", "puesto", "cargo");
  const company = field(record, "company name", "company", "empresa", "organización", "organizacion");
  const started = field(record, "started on", "fecha de inicio", "start date");
  const finished = field(record, "finished on", "fecha de fin", "end date");

  const head = [title, company].filter(Boolean).join(" · ");
  if (!head) {
    const description = field(record, "description", "descripción", "descripcion");
    return description;
  }

  const period = [started, finished].filter(Boolean).join(" - ");
  return period ? `${head} (${period})` : head;
}

function buildSnapshot(directory, url, readPaths) {
  const skillsPath = findFile(directory, SKILLS_FILES);
  const positionsPath = findFile(directory, POSITIONS_FILES);
  const profilePath = findFile(directory, PROFILE_FILES);

  const skills = skillsPath
    ? dedupeCaseInsensitive(
        parseCsvRecords(readFileSync(skillsPath, "utf8")).map(
          (record) => field(record, "name", "nombre", "skill") ?? "",
        ),
      )
    : [];

  const positions = positionsPath
    ? parseCsvRecords(readFileSync(positionsPath, "utf8"))
        .map(describePosition)
        .filter((value) => typeof value === "string" && value.length > 0)
    : [];

  let headline = null;
  if (profilePath) {
    const first = parseCsvRecords(readFileSync(profilePath, "utf8"))[0];
    if (first) headline = field(first, "headline", "titular", "título", "titulo");
  }

  for (const path of [skillsPath, positionsPath, profilePath]) {
    if (path) readPaths.push(path);
  }

  return {
    url,
    headline,
    skills,
    positions,
    updatedAt: null, // se completa en main() con la fecha del export
  };
}

// ---------------------------------------------------------------- main

async function main() {
  const args = parseArgs(process.argv.slice(2));
  if (args.help) {
    console.log(USAGE);
    return;
  }

  const dataDir = resolveDataDir();
  const from = args.from ? resolve(args.from) : join(dataDir, EXPORT_FOLDER);
  const url = args.url || DEFAULT_URL;

  const source = prepareSource(from);
  try {
    if (source.error) {
      console.error(`Error: ${source.error}`);
      console.error("");
      console.error(`LinkedIn no se scrapea: hace falta tu export oficial.`);
      console.error(`  1. LinkedIn > Settings (Configuración y privacidad) > Data privacy > Get a copy of your data.`);
      console.error(`  2. Marcá Skills y Positions (o pedí el archivo completo) y esperá el mail con el .zip.`);
      console.error(`  3. Descomprimí el .zip y copiá los CSV a: ${join(dataDir, EXPORT_FOLDER)}`);
      console.error(`     (mínimo Skills.csv y Positions.csv; Profile.csv es opcional y aporta el headline).`);
      console.error(`También podés apuntar a otra carpeta: node tools/linkedin.mjs --from=/ruta/al/export`);
      process.exitCode = 1;
      return;
    }

    const readPaths = [];
    const snapshot = buildSnapshot(source.directory, url, readPaths);
    snapshot.updatedAt = latestModified(readPaths);

    if (readPaths.length === 0) {
      console.error(`Error: no encontré Skills.csv ni Positions.csv en ${source.directory}`);
      console.error(`Copiá los CSV del export oficial en ${join(dataDir, EXPORT_FOLDER)}/ y volvé a correr.`);
      process.exitCode = 1;
      return;
    }

    const outputPath = args.out ? resolve(args.out) : join(dataDir, "linkedin.json");
    mkdirSync(dirname(outputPath), { recursive: true });
    writeFileSync(outputPath, `${JSON.stringify(snapshot, null, 2)}\n`, "utf8");

    console.log(`LinkedIn · export leído de ${source.directory}`);
    console.log(
      `LinkedIn · ${snapshot.skills.length} skills · ${snapshot.positions.length} posiciones · ` +
        `headline: ${snapshot.headline ?? "sin dato"}`,
    );
    if (snapshot.skills.length > 0) {
      console.log(`Skills: ${snapshot.skills.slice(0, 10).join(", ")}${snapshot.skills.length > 10 ? ", …" : ""}`);
    }
    console.log(`OK · ${outputPath}`);
  } finally {
    source.cleanup?.();
  }
}

main().catch((error) => {
  console.error(`Error: ${error?.message ?? error}`);
  process.exitCode = 1;
});
