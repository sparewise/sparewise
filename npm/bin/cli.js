#!/usr/bin/env node
'use strict';

// Runs the Windows program for this machine (x64 or ARM), both shipped in this package.

const { spawnSync } = require('child_process');
const path = require('path');

const platforms = {
  'win32-x64': 'sparewise.exe',
  'win32-arm64': 'sparewise.exe',
};

const key = `${process.platform}-${process.arch}`;
const executable = platforms[key];

if (!executable) {
  console.error(`Sparewise runs on Windows for now (this is ${key}).`);
  console.error(`Supported: ${Object.keys(platforms).join(', ')}.`);
  process.exit(1);
}

const binary = path.join(__dirname, "..", "vendor", key, executable);
if (!require("fs").existsSync(binary)) {
  console.error(`The Sparewise program for ${key} is missing from this package. Reinstall it.`);
  process.exit(1);
}

const result = spawnSync(binary, process.argv.slice(2), { stdio: 'inherit' });

if (result.error) {
  console.error(`Could not start ${path.basename(binary)}: ${result.error.message}`);
  process.exit(1);
}

// A signal (Ctrl+C) ends the launcher the same way it ended the binary.
if (result.signal) process.kill(process.pid, result.signal);
process.exit(result.status ?? 1);
