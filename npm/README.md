# sparewise

See why your Windows drive is full, and free space in ways you can undo. Developer and AI tool
caches, local models, Docker and WSL disks, browser and editor caches, all from
the command line, and as an MCP server for AI assistants.

```
npx sparewise
```

No account, no telemetry, no admin rights. Windows 10 and 11, x64 and ARM.

```
C:\  520 GB used of 932 GB  (56% full)

  Docker Desktop data     77.0 GB   used 4 days ago
  Ollama models           33.6 GB   used 5 months ago
  Hugging Face cache      30.3 GB   used 6 months ago
  npm cache               17.0 GB   used 3 days ago
  uv cache                 4.9 GB   used 14 days ago
```

## Usage

```
npx sparewise                     scan and print
npx sparewise overview            why the drive is full, in plain parts
npx sparewise free 20GB           plan the fewest caches that rebuild, confirm, apply
npx sparewise plan --compress     shrink folders you have not used in a month
npx sparewise undo <run-id>       put back what a run moved or compressed
npx sparewise --export report.md  write a shareable report
npx sparewise mcp                 run as an MCP server for AI assistants
```

Add `--json` to most commands for scripts and agents.

## How changes are made

- **Scanning changes nothing.**
- **Changes ask a person first**, unless the person's own policy lets an assistant or autopilot apply them alone. Every change goes to the Recycle Bin or is set aside, so it can be put back. Sparewise never empties the Recycle Bin; the only permanent delete is `release`, which needs a person typing DELETE.
- **Only caches that rebuild by themselves** are offered for removal, each with a rule-based verdict and its evidence. Models, virtual disks, projects and your own files are reported with the right way to remove them, never removed by Sparewise.
- **Files in use stay**, and the result says so.

## For AI assistants

`sparewise mcp` is an MCP server with tools for scanning, planning, freeing space and undo.
An assistant can read and plan freely. It can change the disk only within limits you set
(`%LocalAppData%\DevStorage\policy.json`, or Settings in the Sparewise window), and never permanently.

```
claude mcp add sparewise -- npx -y sparewise mcp
codex mcp add sparewise -- npx -y sparewise mcp
```

## The window

A full Windows app with the same engine: Smart Care, a drive map, reports and one-click
connections for Claude, Cursor and VS Code. [Download it here](https://github.com/sparewise/sparewise/releases/latest).

## Licence

Free and open source under the GNU GPL version 3 or later. See LICENSE. Source: https://github.com/sparewise/sparewise
