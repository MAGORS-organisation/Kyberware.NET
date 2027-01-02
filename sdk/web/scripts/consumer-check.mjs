// Installs the packed package into an empty project, as README.md says, and checks that it works there: as an ES module, as
// a CommonJS module, with its types, and as a script tag.
//
//   npm run consumer -- <package.tgz>
import { execFileSync } from 'node:child_process';
import { copyFileSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { basename, join } from 'node:path';
import { fileURLToPath } from 'node:url';
import vm from 'node:vm';

const root = fileURLToPath(new URL('..', import.meta.url));
const [archive] = process.argv.slice(2);
const npm = process.env.npm_execpath;
if (archive === undefined || npm === undefined) {
  console.error('usage: npm run consumer -- <package.tgz>');
  process.exit(2);
}
const { version } = JSON.parse(readFileSync(join(root, 'package.json'), 'utf8'));
const project = mkdtempSync(join(tmpdir(), 'magors-kyberware-web-'));

/** Runs a script of Node.js in the project. Its messages go to the log. */
const run = (...args) => execFileSync(process.execPath, args, { cwd: project, stdio: 'inherit' });
/** Runs code in the project and returns what it prints. */
const print = (...args) => execFileSync(process.execPath, args, { cwd: project, encoding: 'utf8' }).trim();
const expect = (what, actual, expected) => {
  if (actual !== expected) throw new Error(`${what}: ${actual}, expected ${expected}`);
  console.log(`ok  ${what}`);
};

try {
  writeFileSync(join(project, 'package.json'), '{"name":"consumer","private":true}\n');
  copyFileSync(archive, join(project, basename(archive)));
  // The package has no dependencies, so npm needs no registry for it. `npm ci` is what the next computer does.
  const options = ['--offline', '--ignore-scripts', '--no-audit', '--no-fund'];
  run(npm, 'install', `./${basename(archive)}`, ...options);
  run(npm, 'ci', ...options);
  expect('ES module', print('--input-type=module', '-e', "import { VERSION } from '@magors/kyberware-web'; console.log(VERSION)"), version);
  expect('CommonJS module', print('-e', "console.log(require('@magors/kyberware-web').VERSION)"), version);

  // Node.js has one set of declarations for an ES module (.mts) and another one for a CommonJS module (.cts).
  for (const [module, resolution, ...files] of [
    ['esnext', 'bundler', 'consumer.ts'],
    ['node16', 'node16', 'consumer.mts', 'consumer.cts'],
    ['nodenext', 'nodenext', 'consumer.mts', 'consumer.cts'],
  ]) {
    for (const file of files) copyFileSync(join(root, 'consumer/consumer.ts'), join(project, file));
    run(join(root, 'node_modules/typescript/bin/tsc'), '--noEmit', '--strict', '--target', 'es2020', '--lib', 'es2020,dom',
      '--module', module, '--moduleResolution', resolution, ...files);
    console.log(`ok  types, ${resolution}`);
  }

  const page = { console, URL, URLSearchParams, setTimeout, clearTimeout };
  page.globalThis = page;
  vm.runInNewContext(readFileSync(join(project, 'node_modules/@magors/kyberware-web/dist/kyberware.global.js'), 'utf8'), page);
  expect('script tag', page.Kyberware.VERSION, version);
  expect('names of the script tag', Object.keys(page.Kyberware).sort().join(' '),
    'CHANNELS KyberwareError PROBLEM_CODES VERSION createKyberware detect getInstance isDeterministic');
} catch (error) {
  console.error(error.message);
  process.exitCode = 1;
} finally {
  rmSync(project, { recursive: true, force: true });
}
