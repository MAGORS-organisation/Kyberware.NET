// The rules of compare.mjs, and what compare.sh compares, without a stack:
//
//   node --test tests/load/compare.test.mjs

import assert from 'node:assert/strict';
import { execFile, execFileSync } from 'node:child_process';
import { copyFileSync, existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import http from 'node:http';
import { tmpdir } from 'node:os';
import { dirname, join } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';

import { acceptedFor, compare, judge, KINDS, measure, quantile, report } from './compare.mjs';

const HERE = dirname(fileURLToPath(import.meta.url));
const ROOT = join(HERE, '../..');
const read = (path) => readFileSync(join(ROOT, path), 'utf8');

const COST = {
  hot: { valkey: 1, postgres: 0, allocated: 16_000 },
  first: { valkey: 7, postgres: 7, allocated: 62_000 },
  unknown: { valkey: 12, postgres: 2, allocated: 61_000 },
};
/** How much longer the head takes in each of the 12 blocks. */
const slower = (count, ratio, time = 'median') =>
  [...Array(12)].map((_, block) => ({ [time]: block < count ? ratio : 1 }));

/** A measurement of two equal nodes, except for what `head` and `ratios` say about one kind of visit. */
const measured = (kind, head = {}, ratios = slower(0)) =>
  Object.fromEntries(
    KINDS.map((each) => [
      each,
      {
        base: COST[each],
        head: { ...COST[each], ...(each === kind ? head : {}) },
        blocks: (each === kind ? ratios : slower(0)).map(({ median = 1, p95 = 1 }) => ({
          base: { median: 0.5, p95: 2 },
          head: { median: 0.5 * median, p95: 2 * p95 },
        })),
      },
    ]),
  );
/** What the program makes of these measurements. It must not ask for more of them. */
const compared = (measurements, accepted = {}) => {
  const left = [...measurements];
  return compare(async () => left.shift() ?? assert.fail('one measurement too many'), accepted);
};

test('equal nodes have no finding, and a cheaper node has none', () => {
  assert.deepEqual(judge(measured()), []);
  assert.deepEqual(judge(measured('unknown', { valkey: 3, postgres: 1, allocated: 9_000 }, slower(12, 0.5))), []);
});

for (const kind of KINDS) {
  test(`one more command in Valkey is a finding (${kind})`, () => {
    assert.deepEqual(judge(measured(kind, { valkey: COST[kind].valkey + 1 })), [`${kind} valkey`]);
    assert.deepEqual(judge(measured(kind, { valkey: COST[kind].valkey + 0.04 })), []);
  });

  test(`one more scan in PostgreSQL is a finding (${kind})`, () => {
    assert.deepEqual(judge(measured(kind, { postgres: COST[kind].postgres + 1 })), [`${kind} postgres`]);
    assert.deepEqual(judge(measured(kind, { postgres: COST[kind].postgres + 0.04 })), []);
  });

  test(`more than a tenth more memory is a finding (${kind})`, () => {
    assert.deepEqual(judge(measured(kind, { allocated: COST[kind].allocated * 1.11 })), [`${kind} allocated`]);
    assert.deepEqual(judge(measured(kind, { allocated: COST[kind].allocated * 1.09 })), []);
  });

  for (const time of ['median', 'p95']) {
    test(`a slower ${time} is a finding in 10 of 12 blocks and not in 9 (${kind})`, () => {
      assert.deepEqual(judge(measured(kind, {}, slower(10, 1.11, time))), [`${kind} ${time}`]);
      assert.deepEqual(judge(measured(kind, {}, slower(9, 3, time))), []);
      assert.deepEqual(judge(measured(kind, {}, slower(12, 1.09, time))), []);
    });
  }
}

test('two measurements must have a regression, and a third one decides when they do not agree', async () => {
  const equal = measured();
  const slow = measured('hot', {}, slower(12, 1.3));
  const dear = measured('hot', { valkey: 2 });
  const both = measured('hot', { valkey: 2 }, slower(12, 1.3));
  for (const [measurements, regressions] of [
    [[equal, equal], []],
    [[slow, slow], ['hot median']],
    [[slow, equal, slow], ['hot median']],
    [[equal, slow, slow], ['hot median']],
    [[slow, equal, equal], []],
    [[equal, slow, equal], []],
    [[slow, dear, equal], []],
    [[slow, equal, dear], []],
    [[both, dear, dear], ['hot valkey']],
    [[both, slow, equal], ['hot median']],
    [[both, both], ['hot valkey', 'hot median']],
  ]) {
    const result = await compared(measurements);
    assert.deepEqual(result.regressions, regressions);
    assert.equal(result.measurements.length, measurements.length);
  }
});

test('a measurement has the cost and the times of each node', async () => {
  // Each tenth visit takes longer, and a visit to the head needs twice as much of everything but PostgreSQL.
  const nodeWith = (name, factor, connections = () => '7') => {
    let visits = 0;
    return {
      name,
      visit: async () => (++visits % 10 ? 1 : 5) * factor,
      counters: async () => ({
        connections: connections(visits),
        valkey: visits * 3 * factor,
        postgres: visits * 2,
        allocated: visits * 1000 * factor,
      }),
    };
  };
  const result = await measure([nodeWith('base', 1), nodeWith('head', 2)], 0);
  for (const kind of KINDS) {
    assert.deepEqual(result[kind].base, { valkey: 3, postgres: 2, allocated: 1000 });
    assert.deepEqual(result[kind].head, { valkey: 6, postgres: 2, allocated: 2000 });
    assert.equal(result[kind].blocks.length, 12);
    for (const block of result[kind].blocks) {
      assert.deepEqual(block, { base: { median: 1, p95: 5 }, head: { median: 2, p95: 10 } });
    }
  }

  // A new connection starts to count at zero, so the cost would be too low.
  const again = measure([nodeWith('base', 1), nodeWith('head', 1, (visits) => `${visits}`)], 0);
  await assert.rejects(again, /head has no connection to Valkey, or a new one/);
});

test('an accepted change counts for its base only, and only as far as it goes', () => {
  const file = { base: '1.0.0-a3', reason: 'Because.', hot: { valkey: 1 }, time: 0.05 };
  const change = measured('hot', { valkey: 2 }, slower(12, 1.13));
  assert.deepEqual(judge(change, acceptedFor(file, '1.0.0-a3')), []);
  assert.deepEqual(judge(change, acceptedFor(file, '1.0.0-b1')), ['hot valkey', 'hot median']);
  const more = measured('hot', { valkey: 3 }, slower(12, 1.2));
  assert.deepEqual(judge(more, acceptedFor(file, '1.0.0-a3')), ['hot valkey', 'hot median']);
  const elsewhere = measured('first', { valkey: 8 });
  assert.deepEqual(judge(elsewhere, acceptedFor(file, '1.0.0-a3')), ['first valkey']);
});

test('a mistake in accepted.json is an error, for each base', () => {
  const file = { base: '1.0.0-a3', reason: 'Because.' };
  for (const [change, message] of [
    [{ time: '0.1' }, /"time" is not a number/],
    [{ time: -1 }, /"time" is not a number/],
    [{ hot: { valkey: '5' } }, /"hot.valkey" is not a number/],
    [{ hot: { memory: 5 } }, /"hot.memory" is not known/],
    [{ cold: { valkey: 5 } }, /"cold" is not known/],
    [{ base: 'v1.0.0-a3' }, /"base" is not a version/],
    [{ base: undefined }, /"base" is not a version/],
    [{ reason: '' }, /"reason" is missing/],
  ]) {
    assert.throws(() => acceptedFor({ ...file, ...change }, '1.0.0-b1'), message);
  }
});

test('the accepted.json of this tree has no mistake', () => {
  acceptedFor(JSON.parse(read('tests/load/accepted.json')), '1.0.0-a3');
});

test('a measurement that is not complete is an error and not a pass', () => {
  assert.throws(() => judge(measured('hot', { valkey: Number.NaN })), /no value for hot valkey/);
  assert.throws(() => judge(measured('unknown', { allocated: undefined })), /no value for unknown allocated/);
  assert.throws(() => judge(measured('first', {}, [])), /incomplete blocks of first visits/);
  assert.throws(() => judge(measured('hot', {}, slower(1, Number.NaN))), /incomplete blocks of hot visits/);
  // A first visit without a scan or a command: the counter belongs to a different server.
  assert.throws(() => judge(measured('first', { postgres: 0 })), /first postgres does not count/);
  assert.throws(() => judge(measured('first', { valkey: 0 })), /first valkey does not count/);
});

test('the report has each number, the regressions, and the reason of an accepted change', async () => {
  const change = measured('hot', { valkey: 6 }, slower(12, 1.3));
  const hot = 'Short link in the memory of the edge node';
  const text = report('1.0.0-a3', await compared([change, change]), {}).split('\n');
  for (const line of [
    `**Regression** against 1.0.0-a3: ${hot}, commands in Valkey; ${hot}, median of the time (ms).`,
    `| ${hot} | commands in Valkey | 1.00 | 6.00 | 1.05 |`,
    `| ${hot} | median of the time (ms) | 0.500 | 0.650 | 0.550, slower in 12, 12 of 12 blocks |`,
    '| First visit of a short link | p95 of the time (ms) | 2.000 | 2.000 | 2.200, slower in 0, 0 of 12 blocks |',
    '| Unknown slug | allocated bytes | 61000 | 61000 | 67100 |',
  ]) {
    assert.ok(text.includes(line), `${line}\n\nis not in\n\n${text.join('\n')}`);
  }

  const accepted = { base: '1.0.0-a3', reason: 'Because.', hot: { valkey: 5 }, time: 0.3 };
  const passed = report('1.0.0-a3', await compared([change, change], accepted), accepted).split('\n');
  assert.ok(passed.includes('No regression against 1.0.0-a3.'));
  assert.ok(passed.includes(`| ${hot} | commands in Valkey | 1.00 | 6.00 | 6.05 |`));
  assert.ok(passed.includes('Accepted in tests/load/accepted.json: Because.'));
});

test('the report names a finding of only one measurement, with the numbers of this measurement', async () => {
  const slow = measured('unknown', {}, slower(11, 2, 'p95'));
  const text = report('1.0.0-a3', await compared([slow, measured(), measured()]), {});
  for (const line of [
    'No regression against 1.0.0-a3.',
    'Only one of 3 measurements found this, so it is not a regression: Unknown slug, p95 of the time (ms).',
    '| Unknown slug | p95 of the time (ms) | 2.000 | 4.000 | 2.200, slower in 11, 0, 0 of 12 blocks |',
  ]) {
    assert.ok(text.split('\n').includes(line), `${line}\n\nis not in\n\n${text}`);
  }
});

test('a quantile lies between its two neighbours', () => {
  assert.equal(quantile([4, 1, 3, 2], 0.5), 2.5);
  assert.equal(quantile([3, 1, 2], 0.5), 2);
  assert.equal(quantile([...Array(101).keys()], 0.95), 95);
});

test('the workflow compares each change of what a visit goes through', () => {
  const workflow = read('.github/workflows/loadtest.yml');
  const projects = new Set(['Kyberware.Edge']); // and what it references
  for (const project of projects) {
    const file = read(`src/${project}/${project}.csproj`);
    for (const [, reference] of file.matchAll(/<ProjectReference Include="[^"]*?([\w.]+)\.csproj"/g)) {
      projects.add(reference);
    }
    assert.ok(workflow.includes(`- "src/${project}/**"`), `loadtest.yml does not have the path src/${project}/**`);
  }
});

// ---------------------------------------------------------------------------------------------------------------------
// compare.sh, with stand-ins for the programs that need a stack or a network
// ---------------------------------------------------------------------------------------------------------------------

const SKIP = process.platform === 'win32' && 'compare.sh needs Linux';

const folderFor = (t) => {
  const folder = mkdtempSync(join(tmpdir(), 'compare-test-'));
  t.after(() => rmSync(folder, { recursive: true }));
  return folder;
};

/** Runs a compare.sh. Each stand-in is a Bash script, and `calls` has what docker, git and node were called with. */
async function run(folder, standIns, { script = join(HERE, 'compare.sh'), ...env } = {}) {
  for (const [name, body] of Object.entries(standIns)) {
    writeFileSync(join(folder, name), `#!/bin/bash\n${body}\n`, { mode: 0o755 });
  }
  const log = join(folder, 'calls.log');
  writeFileSync(log, '');
  const options = {
    encoding: 'utf8',
    env: {
      PATH: `${folder}:${process.env.PATH}`,
      LOG: log,
      KYBERWARE_EDGE_IMAGE: 'new-edge',
      KYBERWARE_CONTROL_IMAGE: 'new-control',
      ...env,
    },
  };
  const result = await new Promise((resolve) => {
    execFile('bash', [script, folder], options, (error, stdout, stderr) =>
      resolve({ status: error ? error.code : 0, stdout, stderr }));
  });
  return { ...result, calls: readFileSync(log, 'utf8').trim().split('\n') };
}

const LOG_IMAGES =
  'echo "${KYBERWARE_EDGE_IMAGE-none} ${KYBERWARE_CONTROL_IMAGE-none} ${KYBERWARE_VERSION-none} $*" >> "$LOG"';
const DOCKER = `${LOG_IMAGES}; echo 127.0.0.1:1`;
const GIT = 'echo "git $*" >> "$LOG"; case "$*" in *archive*) tar -c -T /dev/null ;; esac';
/** Answers for the control plane, and for GitHub: each version has a release page there, except for STOPPED. */
const CURL = `case "$*" in
  *https://api.github.com/repos/example/kyberware/releases/tags/v$STOPPED) echo 404 ;;
  *https://api.github.com/*) echo 200 ;;
  *) echo '{"id": "1"}' ;;
esac`;
const WRITES_A_RESULT = 'echo {} > "$out/compare.json"';
/** Writes an empty object in the place of the seeder, and does `body` in the place of compare.mjs. */
const node = (body) => `echo "node $1" >> "$LOG"; out=$(printf '%s\\n' "$@" | sed -n '/^--out$/{n;p}')
  case "$1" in *seed.js) echo {} > "$out" ;; *compare.mjs) ${body} ;; esac`;
const refuses = (call) => `case "$*" in ${call.replaceAll(' ', '\\ ')}) exit 1 ;; esac; ${DOCKER}`;

for (const [name, status, message, standIns = {}] of [
  ['no regression', 0, /^$/],
  ['a regression', 1, /^$/, { node: node(`${WRITES_A_RESULT}; exit 1`) }],
  ['a stack does not start', 2, /the stack of head did not start/, { docker: refuses('*compare-head * up *') }],
  ['a database does not answer', 2, /stopped at line \d+/, { docker: refuses('*compare-base * exec *') }],
  ['the program crashes, and Node ends with 1 too', 2, /there is no result/, { node: node('exit 1') }],
  ['the program ends without a result', 2, /there is no result/, { node: node('exit 0') }],
]) {
  test(`compare.sh ends with ${status}: ${name}`, { skip: SKIP }, async (t) => {
    const folder = folderFor(t);
    // The result of an earlier run must not count.
    writeFileSync(join(folder, 'compare.json'), 'old');
    const { stderr, calls, ...ended } = await run(
      folder,
      { docker: DOCKER, git: GIT, curl: CURL, node: node(WRITES_A_RESULT), ...standIns },
      { KYBERWARE_COMPARE_BASE: '1.0.0-a3' },
    );
    assert.equal(ended.status, status, stderr);
    assert.match(stderr, message);
    assert.equal(existsSync(join(folder, 'compare.json')), status !== 2);
    // Both stacks are removed at the end, whatever happened.
    assert.match(calls.at(-2), /compare-base .* down --volumes/);
    assert.match(calls.at(-1), /compare-head .* down --volumes/);
  });
}

/** A source tree with only what compare.sh reads. */
function treeWith(folder, version, releases, linked = releases) {
  const [prefix, suffix] = version.split(/-(.*)/);
  const properties = [`    <VersionPrefix>${prefix}</VersionPrefix>`];
  if (suffix) properties.push(`    <VersionSuffix>${suffix}</VersionSuffix>`);
  mkdirSync(join(folder, 'tree/tests/load'), { recursive: true });
  writeFileSync(join(folder, 'tree/Directory.Build.props'), properties.map((line) => `${line}\r\n`).join(''));
  const headings = releases.map((release) => `## [${release}] - 2026-12-26\n\n- A change of [a link](README.md).\n`);
  const links = linked.map((release) => `[${release}]: https://github.com/example/kyberware/releases/tag/v${release}`);
  const changelog = ['# Changelog\n', '## [Unreleased]\n', ...headings, ...links, ''];
  writeFileSync(join(folder, 'tree/CHANGELOG.md'), changelog.join('\n'));
  copyFileSync(join(HERE, 'compare.sh'), join(folder, 'tree/tests/load/compare.sh'));
  return join(folder, 'tree/tests/load/compare.sh');
}

for (const [name, version, releases, base, env = {}] of [
  ['between two releases', '1.0.0-b1-dev', ['1.0.0-a3', '1.0.0-a2'], '1.0.0-a3'],
  ['on a release branch, and on its tag', '1.0.0-b1', ['1.0.0-b1', '1.0.0-a3', '1.0.0-a2'], '1.0.0-a3'],
  ['for a stable release', '1.0.0', ['1.0.0', '1.0.0-RC1'], '1.0.0-RC1'],
  // Its branch comes from 1.0.0, so its changelog does not have 1.1.0-a1.
  ['for a correction of 1.0.0', '1.0.1', ['1.0.1', '1.0.0'], '1.0.0'],
  // Their tags stay. But against 1.0.0-b2, the regression that stopped 1.0.0-b2 would pass.
  ['after two versions that the release workflow stopped', '1.0.0-b3', ['1.0.0-b3', '1.0.0-b2', '1.0.0-b1', '1.0.0-a3'],
    '1.0.0-a3', { STOPPED: '1.0.0-b[12]' }],
  ['by hand', '1.0.0-b1-dev', ['1.0.0-a3', '1.0.0-a2'], '1.0.0-a2', { KYBERWARE_COMPARE_BASE: 'v1.0.0-a2' }],
]) {
  test(`compare.sh compares with the previous release: ${name}`, { skip: SKIP }, async (t) => {
    const folder = folderFor(t);
    const script = treeWith(folder, version, releases);
    const { status, stderr, calls } = await run(
      folder, { docker: DOCKER, git: GIT, curl: CURL, node: node(WRITES_A_RESULT) }, { script, ...env });
    assert.equal(status, 0, stderr);
    assert.ok(calls.some((call) => call.endsWith(` archive v${base} deploy tests/load`)), calls.join('\n'));

    // The base has the images and the files of its release, and the head has the ones of this tree.
    const [ofBase, ofHead] = ['base', 'head'].map((side) =>
      calls.filter((call) => call.includes(` kyberware-compare-${side} `)));
    assert.ok(ofBase.length > 5 && ofHead.length > 5);
    for (const call of ofBase) {
      assert.ok(call.startsWith(`none none ${base} `), call);
      assert.match(call, / -f \/\S+\/base\/deploy\/docker-compose\.yml /);
    }
    for (const call of ofHead) {
      assert.ok(call.startsWith('new-edge new-control '), call);
      assert.ok(call.includes(` -f ${folder}/tree/deploy/docker-compose.yml `), call);
    }
    const [seederOfBase, seederOfHead] = calls.filter((call) => call.endsWith('/tests/load/seed.js'));
    assert.match(seederOfBase, /^node \/\S+\/base\/tests\/load\/seed\.js$/);
    assert.equal(seederOfHead, `node ${folder}/tree/tests/load/seed.js`);
  });
}

test('compare.sh finds the previous release in the files of this tree', { skip: SKIP }, async (t) => {
  const { calls } = await run(folderFor(t), { docker: DOCKER, git: GIT, curl: CURL, node: node(WRITES_A_RESULT) });
  const [, version] = /<VersionPrefix>(.+)<\/VersionPrefix>/.exec(read('Directory.Build.props'));
  const [, suffix] = /<VersionSuffix>(.+)<\/VersionSuffix>/.exec(read('Directory.Build.props')) ?? [];
  const releases = [...read('CHANGELOG.md').matchAll(/^## \[(\d[^\]]*)\]/gm)].map(([, release]) => release);
  const previous = releases.find((release) => release !== [version, suffix].filter(Boolean).join('-'));
  assert.ok(calls.some((call) => call.endsWith(` archive v${previous} deploy tests/load`)), calls.join('\n'));
});

for (const [name, version, releases, message, { linked, curl = CURL } = {}] of [
  ['a previous release', '1.0.0-a1', ['1.0.0-a1'], /CHANGELOG\.md has no release before 1\.0\.0-a1/],
  ['the tag of the previous release', '1.0.0-a2', ['1.0.0-a2', '1.0.0-a1'], /there is no tag v1\.0\.0-a1/],
  // Otherwise the tag of a release is compared with itself, which always passes.
  ['its own version', '', ['1.0.0-a2', '1.0.0-a1'], /Directory\.Build\.props has no version/],
  // Otherwise a release looks like a stopped version, and the script takes an older one without a word.
  ['the link of a release', '1.0.0-a2', ['1.0.0-a2', '1.0.0-a1'], /has no link .* of 1\.0\.0-a1/, { linked: [] }],
  ['an answer of GitHub', '1.0.0-a2', ['1.0.0-a2', '1.0.0-a1'], /not say whether 1\.0\.0-a1/, { curl: 'echo 403' }],
]) {
  test(`compare.sh stops without ${name}`, { skip: SKIP }, async (t) => {
    const folder = folderFor(t);
    const { status, stderr } = await run(
      folder,
      { docker: DOCKER, git: 'exit 1', curl, node: node(WRITES_A_RESULT) },
      { script: treeWith(folder, version, releases, linked) },
    );
    assert.equal(status, 2);
    assert.match(stderr, message);
  });
}

test('compare.sh gets a missing tag, and the clone keeps its history', { skip: SKIP }, async (t) => {
  const folder = folderFor(t);
  const script = treeWith(folder, '1.0.0-b1-dev', ['1.0.0-a3']);
  mkdirSync(join(folder, 'tree/deploy'));
  writeFileSync(join(folder, 'tree/deploy/docker-compose.yml'), '');
  const author = ['-c', 'user.name=Test', '-c', 'user.email=test@example.invalid'];
  const git = (...args) => execFileSync('git', [...author, ...args], { encoding: 'utf8' }).trim();
  const tree = join(folder, 'tree');
  git('init', '-q', '-b', 'develop', tree);
  for (const message of ['1', '2', '3']) git('-C', tree, 'commit', '-q', '--allow-empty', '-m', message);
  git('-C', tree, 'add', '.');
  git('-C', tree, 'commit', '-q', '-m', 'release');
  git('-C', tree, 'tag', 'v1.0.0-a3');
  const clone = join(folder, 'clone');
  git('clone', '-q', '--no-tags', `file://${tree}`, clone);

  const { status, stderr } = await run(
    folder,
    { docker: DOCKER, curl: CURL, node: node(WRITES_A_RESULT) },
    { script: script.replace(tree, clone) },
  );
  assert.equal(status, 0, stderr);
  assert.equal(git('-C', clone, 'tag'), 'v1.0.0-a3');
  assert.equal(git('-C', clone, 'rev-list', '--count', 'HEAD'), '4');
});

/** An edge node with its control plane and its stores. It counts its visits. Each one costs more on a dearer node. */
async function standInNode(t, { dearer = false, status = 302 }) {
  let visits = 0;
  const server = http.createServer({ keepAliveTimeout: 60_000 }, (request, response) => {
    const answers = {
      '/api/v1/domains': () => '{"id": "1"}',
      '/metrics': () => `dotnet_gc_heap_total_allocated_total ${visits * (dearer ? 1500 : 1000)}`,
      '/valkey': () =>
        // The second connection is the one of a different client.
        `id=1 addr=10.0.0.2:7 tot-cmds=${visits * (dearer ? 4 : 3)}\nid=2 addr=10.0.0.3:7 tot-cmds=${visits ** 2}`,
      '/postgres': () => `${visits * 2}`,
    };
    if (request.url === '/api/v1/links/bulk') {
      let body = '';
      request.on('data', (part) => (body += part));
      request.on('end', () => response.end(body.replace(/^{"ref":"(\d+)".*$/gm, '{"ref":"$1","ok":true}')));
    } else if (request.url in answers) {
      response.end(answers[request.url]());
    } else {
      visits++;
      response.writeHead(request.url.startsWith('/zz') ? 404 : status).end();
    }
  });
  await new Promise((resolve) => server.listen(0, '127.0.0.1', resolve));
  t.after(() => {
    server.closeAllConnections();
    server.close();
  });
  return server.address().port;
}

/**
 * Runs the complete comparison. Only docker and git are stand-ins. The id of a container is the port of its node.
 * accepted.json never has an entry for the base 0.0.0, so the next accepted change does not change the result.
 */
async function compareNodes(t, base, head) {
  const folder = folderFor(t);
  const [basePort, headPort] = [await standInNode(t, base), await standInNode(t, head)];
  // The seconds that the statistics of PostgreSQL need have no use here.
  const noWait = `import timers from 'node:timers/promises'; import { syncBuiltinESMExports } from 'node:module';
    timers.setTimeout = async () => {}; syncBuiltinESMExports();`;
  const ended = await run(
    folder,
    {
      docker: `${LOG_IMAGES}
        port=${basePort}; case "$*" in *compare-head*) port=${headPort} ;; esac
        case "$*" in
          *" port "*) echo "127.0.0.1:$port" ;;
          *" ps "*) echo "$port" ;;
          inspect*) echo 10.0.0.2 ;;
          exec*client\\ list) curl -s "http://127.0.0.1:$2/valkey" ;;
          exec*) curl -s "http://127.0.0.1:$2/postgres" ;;
        esac`,
      git: `case "$*" in *archive*) tar -c -C "${ROOT}" tests/load ;; esac`,
    },
    { KYBERWARE_COMPARE_BASE: '0.0.0', NODE_OPTIONS: `--import=data:text/javascript,${encodeURIComponent(noWait)}` },
  );
  const written = (name) => existsSync(join(folder, name)) && readFileSync(join(folder, name), 'utf8');
  return { ...ended, text: written('compare.md'), result: JSON.parse(written('compare.json') || 'null') };
}

test('a complete run finds a more expensive visit', { skip: SKIP }, async (t) => {
  const { status, stderr, text, result } = await compareNodes(t, {}, { dearer: true });
  assert.equal(status, 1, stderr);
  assert.match(text, /^\*\*Regression\*\* against 0\.0\.0: /);
  for (const kind of KINDS) {
    assert.deepEqual(result.measurements[0][kind].base, { valkey: 3, postgres: 2, allocated: 1000 });
    assert.deepEqual(result.measurements[0][kind].head, { valkey: 4, postgres: 2, allocated: 1500 });
    // The times are real ones, so the test does not say anything about them.
    for (const [name, found] of [['valkey', true], ['postgres', false], ['allocated', true]]) {
      assert.equal(result.regressions.includes(`${kind} ${name}`), found, `${kind} ${name}\n\n${text}`);
    }
  }
});

test('a complete run stops at a wrong answer', { skip: SKIP }, async (t) => {
  const { status, stderr, result } = await compareNodes(t, {}, { status: 503 });
  assert.equal(status, 2);
  assert.match(stderr, /head answered 503 and not 302/);
  assert.equal(result, null);
});
