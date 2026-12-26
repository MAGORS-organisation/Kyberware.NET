// The rules of compare.mjs and the exit status of compare.sh, without a stack:
//
//   node --test tests/load/compare.test.mjs

import assert from 'node:assert/strict';
import { spawnSync } from 'node:child_process';
import { existsSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';

import { acceptedFor, BLOCKS, inBoth, judge, KINDS, quantile, report, SLOWER_BLOCKS } from './compare.mjs';

const COST = {
  hot: { valkey: 1, postgres: 0, allocated: 16_000 },
  first: { valkey: 7, postgres: 7, allocated: 62_000 },
  unknown: { valkey: 12, postgres: 2, allocated: 61_000 },
};
/** How much longer the head takes in each block. */
const slower = (count, ratio, time = 'median') =>
  [...Array(BLOCKS)].map((_, block) => ({ [time]: block < count ? ratio : 1 }));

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
const names = (findings) => findings.map(({ kind, name }) => `${kind} ${name}`);

test('equal nodes have no finding, and a cheaper node has none', () => {
  assert.deepEqual(judge(measured()), []);
  assert.deepEqual(judge(measured('unknown', { valkey: 3, postgres: 1, allocated: 9_000 }, slower(BLOCKS, 0.5))), []);
});

for (const kind of KINDS) {
  test(`one more command in Valkey is a finding (${kind})`, () => {
    assert.deepEqual(names(judge(measured(kind, { valkey: COST[kind].valkey + 1 }))), [`${kind} valkey`]);
    assert.deepEqual(judge(measured(kind, { valkey: COST[kind].valkey + 0.04 })), []);
  });

  test(`one more scan in PostgreSQL is a finding (${kind})`, () => {
    assert.deepEqual(names(judge(measured(kind, { postgres: COST[kind].postgres + 1 }))), [`${kind} postgres`]);
    assert.deepEqual(judge(measured(kind, { postgres: COST[kind].postgres + 0.04 })), []);
  });

  test(`more than a tenth more memory is a finding (${kind})`, () => {
    assert.deepEqual(names(judge(measured(kind, { allocated: COST[kind].allocated * 1.11 }))), [`${kind} allocated`]);
    assert.deepEqual(judge(measured(kind, { allocated: COST[kind].allocated * 1.09 })), []);
  });

  for (const time of ['median', 'p95']) {
    test(`a slower ${time} is a finding only in almost all blocks (${kind})`, () => {
      assert.deepEqual(names(judge(measured(kind, {}, slower(SLOWER_BLOCKS, 1.3, time)))), [`${kind} ${time}`]);
      assert.deepEqual(judge(measured(kind, {}, slower(SLOWER_BLOCKS - 1, 1.3, time))), []);
      assert.deepEqual(judge(measured(kind, {}, slower(BLOCKS, 1.09, time))), []);
    });
  }
}

test('only what two measurements have in common is a finding', () => {
  const first = judge(measured('hot', { valkey: 2, allocated: 20_000 }));
  const second = judge(measured('hot', { valkey: 2 }, slower(BLOCKS, 1.3)));
  assert.deepEqual(names(inBoth(first, second)), ['hot valkey']);
});

test('an accepted change counts for its base only, and only as far as it goes', () => {
  const file = { base: '1.0.0-a3', reason: 'Because.', hot: { valkey: 1 }, time: 0.05 };
  const change = measured('hot', { valkey: 2 }, slower(BLOCKS, 1.13));
  assert.deepEqual(judge(change, acceptedFor(file, '1.0.0-a3')), []);
  assert.deepEqual(names(judge(change, acceptedFor(file, '1.0.0-b1'))), ['hot valkey', 'hot median']);
  const more = measured('hot', { valkey: 3 }, slower(BLOCKS, 1.2));
  assert.deepEqual(names(judge(more, acceptedFor(file, '1.0.0-a3'))), ['hot valkey', 'hot median']);
  const elsewhere = measured('first', { valkey: 8 });
  assert.deepEqual(names(judge(elsewhere, acceptedFor(file, '1.0.0-a3'))), ['first valkey']);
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
  acceptedFor(JSON.parse(readFileSync(new URL('accepted.json', import.meta.url), 'utf8')), '1.0.0-a3');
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

test('the report has each number, the findings, and the reason of an accepted change', () => {
  const change = measured('hot', { valkey: 6 }, slower(BLOCKS, 1.3));
  const text = report('1.0.0-a3', change, judge(change), {});
  const hot = 'Short link in the memory of the edge node';
  for (const line of [
    `**Regression** against 1.0.0-a3: ${hot}, commands in Valkey; ${hot}, median of the time (ms).`,
    `| ${hot} | commands in Valkey | 1.00 | 6.00 | 1.05 |`,
    `| ${hot} | median of the time (ms) | 0.500 | 0.650 | 0.550, slower in 12 of 12 blocks |`,
    '| First visit of a short link | p95 of the time (ms) | 2.000 | 2.000 | 2.200, slower in 0 of 12 blocks |',
    '| Unknown slug | allocated bytes | 61000 | 61000 | 67100 |',
  ]) {
    assert.ok(text.split('\n').includes(line), `${line}\n\nis not in\n\n${text}`);
  }

  const accepted = { base: '1.0.0-a3', reason: 'Because.', hot: { valkey: 5 }, time: 0.3 };
  const passed = report('1.0.0-a3', change, judge(change, accepted), accepted).split('\n');
  assert.ok(passed.includes('No regression against 1.0.0-a3.'));
  assert.ok(passed.includes(`| ${hot} | commands in Valkey | 1.00 | 6.00 | 6.05 |`));
  assert.ok(passed.includes('Accepted in tests/load/accepted.json: Because.'));
});

test('a quantile lies between its two neighbours', () => {
  assert.equal(quantile([4, 1, 3, 2], 0.5), 2.5);
  assert.equal(quantile([3, 1, 2], 0.5), 2);
  assert.equal(quantile([...Array(101).keys()], 0.95), 95);
});

test('the workflow compares each change of what a visit goes through', () => {
  const root = new URL('../../', import.meta.url);
  const read = (path) => readFileSync(new URL(path, root), 'utf8');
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

const SKIP = process.platform === 'win32' && 'compare.sh needs Linux';
const WRITES_A_RESULT = 'echo {} > "$out/compare.json"';

for (const [name, status, message, { refused = 'nothing', program = WRITES_A_RESULT } = {}] of [
  ['no regression', 0, /^$/],
  ['a regression', 1, /^$/, { program: `${WRITES_A_RESULT}; exit 1` }],
  ['a stack does not start', 2, /the stack of head did not start/, { refused: 'compare-head * up *' }],
  ['a database does not answer', 2, /stopped at line \d+/, { refused: 'compare-base * exec *' }],
  ['the program crashes, and Node ends with 1 too', 2, /there is no result/, { program: 'exit 1' }],
  ['the program ends without a result', 2, /there is no result/, { program: 'exit 0' }],
]) {
  test(`compare.sh ends with ${status}: ${name}`, { skip: SKIP }, (t) => {
    const folder = mkdtempSync(join(tmpdir(), 'compare-test-'));
    t.after(() => rmSync(folder, { recursive: true }));
    // Stand-ins for the programs that need a stack, a release or a network.
    for (const [command, script] of Object.entries({
      docker: `echo "$*" >> "${folder}/docker.log"
        case "$*" in *${refused.replaceAll(' ', '\\ ')}*) exit 1 ;; esac
        echo 127.0.0.1:1`,
      git: 'case "$*" in *archive*) tar -c -T /dev/null ;; esac',
      curl: `echo '{"id": "1"}'`,
      node: `out=$(printf '%s\\n' "$@" | sed -n '/^--out$/{n;p}')
        case "$1" in *compare.mjs) ${program} ;; esac`,
    })) {
      writeFileSync(join(folder, command), `#!/bin/bash\n${script}\n`, { mode: 0o755 });
    }
    // The result of an earlier run must not count.
    writeFileSync(join(folder, 'compare.json'), 'old');

    const run = spawnSync('bash', [fileURLToPath(new URL('compare.sh', import.meta.url)), folder], {
      encoding: 'utf8',
      env: {
        PATH: `${folder}:${process.env.PATH}`,
        KYBERWARE_COMPARE_BASE: '1.0.0-a3',
        KYBERWARE_EDGE_IMAGE: 'edge',
        KYBERWARE_CONTROL_IMAGE: 'control',
      },
    });
    assert.equal(run.status, status, run.stderr);
    assert.match(run.stderr, message);
    assert.equal(existsSync(join(folder, 'compare.json')), status !== 2);
    // Both stacks are removed at the end, whatever happened.
    const last = readFileSync(join(folder, 'docker.log'), 'utf8').trim().split('\n').slice(-2);
    assert.match(last[0], /compare-base .* down --volumes/);
    assert.match(last[1], /compare-head .* down --volumes/);
  });
}
