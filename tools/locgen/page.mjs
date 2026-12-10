// Builds packaging/website/folders/index.html from locations.json (written by `dotnet run -- locations.json`).
// The same as page.py, for PCs without a working Python. Run both steps after changing KnownLocations, so the
// public list always matches what the app does.
import fs from "node:fs";
import path from "node:path";

const [src, site] = process.argv.slice(2);
const rows = JSON.parse(fs.readFileSync(src, "utf8").replace(/^﻿/, ""));
// Some templates are built from the Windows user name (Bazel's _bazel_<name>); never publish this PC's.
const user = process.env.USERNAME ?? "";
for (const r of rows)
  if (user && (r.PathTemplate ?? "").toLowerCase().includes(user.toLowerCase()))
    r.PathTemplate = r.PathTemplate.replace(new RegExp(user.replace(/[.*+?^${}()|[\]\\]/g, "\\$&"), "gi"), "%UserName%");

const template = fs.readFileSync(path.join(site, "docker-disk-space", "index.html"), "utf8");
let [head, rest] = template.split("<main><article>");
const foot = rest.split("<h2>Sparewise does this safely</h2>")[1];
head = head.replace("Docker is using too much disk space on Windows | Sparewise",
                    "Every folder Sparewise knows, and what it does with each | Sparewise");
head = head.replace("Why Docker Desktop's disk keeps growing on Windows, how to reclaim the space by hand, and how Sparewise does it safely.",
                    "The full list of developer, AI and Windows folders Sparewise recognises: what each is, whether it is safe to clear, and why.");

const GROUPS = [["PackageCache", "Package and build caches"], ["IdeCache", "Editors, browsers and tools"],
                ["AiModels", "AI models"], ["Containers", "Containers and virtual disks"]];

const e = s => (s ?? "").replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;").replace(/'/g, "&#x27;");
const verdict = r => r.Offered
  ? '<strong style="color:var(--good)">Offered: rebuilds by itself</strong>'
  : r.Reason && r.Reason.includes("must stay")
    ? "<strong>Only old files, with its own command</strong>"
    : "<strong>Reported only, never removed by Sparewise</strong>";

const offered = rows.filter(r => r.Offered).length;
const out = [`<h1>Every folder Sparewise knows</h1>
<p><strong>${rows.length} folders</strong> on Windows. <strong>${offered}</strong> are offered for clearing, because the program that made them rebuilds them when needed. The rest are reported so you know what they are, and Sparewise never removes them.</p>
<p class="meta">This list comes from the app itself, so it is exactly what Sparewise does. Anything it offers goes to the Recycle Bin, never deleted permanently. See also <a href="/how-it-decides/">how it decides what is safe</a>.</p>
`];
for (const [key, title] of GROUPS) {
  const group = rows.filter(r => r.Category === key).sort((a, b) => a.DisplayName.toLowerCase().localeCompare(b.DisplayName.toLowerCase()));
  if (group.length === 0) continue;
  out.push(`<h2 id="${key.toLowerCase()}">${e(title)}</h2>`);
  for (const r of group) {
    out.push(`<h3 id="${e(r.Id)}">${e(r.DisplayName)}</h3>`);
    // Names and verdicts only: the exact locations are what the app knows, not what a reader needs.
    out.push(`<p>${verdict(r)}</p>`);
    if (r.Plain) out.push(`<p>${e(r.Plain)}</p>`);
    if (r.CleanupCommand) out.push(`<p class="meta">Its own command: <code>${e(r.CleanupCommand)}</code></p>`);
    if (r.SelfCleaning) out.push(`<p class="meta">${e(r.SelfCleaning)}</p>`);
  }
}

const page = head + "<main><article>\n" + out.join("\n") + "\n<h2>Try it</h2>" + foot;
fs.mkdirSync(path.join(site, "folders"), { recursive: true });
fs.writeFileSync(path.join(site, "folders", "index.html"), page.replace(/\r\n/g, "\n"));
console.log(rows.length, "rows written");
