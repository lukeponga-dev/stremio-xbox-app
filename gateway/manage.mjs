import crypto from "node:crypto";
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";
import { generateAccessCode, hashCredential } from "./server.mjs";

const __filename = fileURLToPath(import.meta.url);
const __dirname = path.dirname(__filename);
const DEFAULT_CONFIG = path.join(__dirname, "config.local.json");
const EXAMPLE_CONFIG = path.join(__dirname, "config.example.json");

function loadEditableConfig(configPath) {
  if (fs.existsSync(configPath)) {
    return JSON.parse(fs.readFileSync(configPath, "utf8"));
  }
  return JSON.parse(fs.readFileSync(EXAMPLE_CONFIG, "utf8"));
}

function saveConfig(configPath, cfg) {
  fs.writeFileSync(configPath, `${JSON.stringify(cfg, null, 2)}\n`, "utf8");
}

function usage() {
  console.log(`Usage: node gateway/manage.mjs <command> [args] [--config <path>]

Commands:
  init                                Create config.local.json from config.example.json
  add-tester <name> [code]            Add a tester (generates a code if omitted; prints it once)
  revoke-tester <name>                Revoke a tester immediately
  list-testers                        List configured tester names (never prints hashes or codes)
  allow-media <id> <hash> <index>     Allow an (info_hash, file_index) selection under <id>
  list-media                          List allowlisted media entries
  generate-code                       Print a fresh cryptographically random access code
`);
}

const args = process.argv.slice(2);
let configPath = DEFAULT_CONFIG;
const positional = [];
for (let i = 0; i < args.length; i += 1) {
  if (args[i] === "--config" && args[i + 1]) {
    configPath = path.resolve(args[++i]);
  } else if (args[i] === "--help" || args[i] === "-h") {
    usage();
    process.exit(0);
  } else {
    positional.push(args[i]);
  }
}

const [command, ...rest] = positional;
if (!command) {
  usage();
  process.exit(1);
}

const cfg = loadEditableConfig(configPath);
cfg.testers ??= {};
cfg.media ??= [];

switch (command) {
  case "init": {
    if (fs.existsSync(configPath)) {
      console.log(`Config already exists at ${configPath}`);
    } else {
      saveConfig(configPath, cfg);
      console.log(`Created ${configPath}`);
    }
    break;
  }

  case "generate-code": {
    console.log(generateAccessCode());
    break;
  }

  case "add-tester": {
    const [name, suppliedCode] = rest;
    if (!name) {
      console.error("Error: tester name is required.");
      process.exit(1);
    }
    const code = suppliedCode || generateAccessCode();
    const digest = hashCredential(code);
    cfg.testers[name] = { sha256: digest };
    saveConfig(configPath, cfg);
    console.log(`Added tester "${name}" to ${configPath}`);
    if (!suppliedCode) {
      console.log(`Access code (save now — not stored in plaintext): ${code}`);
    }
    break;
  }

  case "revoke-tester": {
    const [name] = rest;
    if (!name || !(name in cfg.testers)) {
      console.error(`Error: tester "${name || ""}" not found.`);
      process.exit(1);
    }
    delete cfg.testers[name];
    saveConfig(configPath, cfg);
    console.log(`Revoked tester "${name}" in ${configPath}`);
    break;
  }

  case "list-testers": {
    const names = Object.keys(cfg.testers);
    if (names.length === 0) {
      console.log("(no testers configured)");
    } else {
      for (const name of names) console.log(name);
    }
    break;
  }

  case "allow-media": {
    const [id, hash, indexStr] = rest;
    const index = Number(indexStr);
    if (!id || !hash || !Number.isInteger(index) || index < -1) {
      console.error("Error: usage: allow-media <id> <info_hash> <file_index>");
      process.exit(1);
    }
    const normalizedHash = hash.trim().toLowerCase();
    if (!/^([0-9a-f]{40}|[0-9a-f]{64})$/.test(normalizedHash)) {
      console.error("Error: info_hash must be a 40- or 64-character hex string.");
      process.exit(1);
    }
    const existingIdx = cfg.media.findIndex((m) => m.id === id);
    const record = { id, infoHash: normalizedHash, fileIndex: index };
    if (existingIdx >= 0) cfg.media[existingIdx] = record;
    else cfg.media.push(record);
    saveConfig(configPath, cfg);
    console.log(`Allowed media "${id}" -> ${normalizedHash}/${index}`);
    break;
  }

  case "list-media": {
    if (cfg.media.length === 0) {
      console.log("(no allowlisted media)");
    } else {
      for (const item of cfg.media) {
        console.log(`${item.id}\t${item.infoHash}\tindex=${item.fileIndex}`);
      }
    }
    break;
  }

  default: {
    console.error(`Unknown command: ${command}`);
    usage();
    process.exit(1);
  }
}
