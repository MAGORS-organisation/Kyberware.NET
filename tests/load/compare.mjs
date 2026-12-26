#!/usr/bin/env node
//
// Kyberware — compares a visit of a short link at two edge nodes: the one of the previous release (base) and the one
// of this tree (head). compare.sh starts the two and runs this program.
//
// The budgets of resolve.js are more than ten times above what a redirect needs, and two rented machines differ by up
// to 40 %. So a budget finds a disaster and no regression. This program finds a regression, because both nodes run on
// one machine at the same time. It makes three kinds of visits:
//
//   hot      the node has the link in its memory
//   first    nobody visited the link before, so the node reads it from PostgreSQL and writes it to Valkey
//   unknown  the slug does not exist
//
// and it compares two things for each of them:
//
//   cost     Commands in Valkey, scans in PostgreSQL, and allocated memory of a visit. The machine has almost no
//            effect on these numbers.
//   time     Each node gets one visit, in a random order, again and again. So what disturbs the machine disturbs both
//            nodes. The median and the p95 are compared block by block, and a regression must show in almost all of
//            the blocks. This finds a median that is 20 % slower, and a p95 that is 30 % slower. A smaller difference
//            can pass.
//
// It measures twice, and a third time when the two measurements do not agree. A regression is what two of them have.
//
// The request limits of the nodes stay on, because their cost is a part of a visit. Each visit comes from a different
// client network, so no network reaches its limit.
//
// If a visit costs more on purpose, the change goes to accepted.json, with the version of the base. The entry has no
// effect when the base is a different version, thus it ends with the next release:
//
//   {
//     "base": "1.0.0-a3",
//     "reason": "Why a visit costs more, and why this is worth it.",
//     "hot": { "valkey": 5, "postgres": 1, "allocated": 2000 },    more for each visit: commands, scans, bytes
//     "first": { "valkey": 5 },
//     "unknown": { "valkey": 5 },
//     "time": 0.1                                                  one more tenth of the time, for each kind
//   }
//
// Exit status: 0 no regression, 1 regression, 2 the comparison was not possible.

import { execFileSync } from 'node:child_process';
import { mkdirSync, readFileSync, realpathSync, writeFileSync } from 'node:fs';
import http from 'node:http';
import { setTimeout as sleep } from 'node:timers/promises';
import { fileURLToPath } from 'node:url';
import { parseArgs } from 'node:util';

export const KINDS = ['hot', 'first', 'unknown'];
const COSTS = ['valkey', 'postgres', 'allocated'];
const TIMES = { median: 0.5, p95: 0.95 }; // the usual visit, and the slow ones

const LIMITS = {
  // More commands in Valkey (those of a script count too) and more scans of a table or an index, for each visit. The
  // node sends some commands on a clock, and it reads an entry of its memory again after 30 s. The rest is exact.
  valkey: { hot: 0.05, first: 0.5, unknown: 0.5 },
  postgres: { hot: 0.05, first: 0.5, unknown: 0.5 },
  // Shares of the base. Two processes of one image differ by some per cent, so a tenth is the smallest difference that
  // is reported.
  allocated: 0.1,
  time: 0.1,
};

const BLOCKS = 12;
// Without a change, a block is slower or faster with the same probability. Then 10 or more slower blocks of 12 have a
// probability of 2 % at most, whatever the noise of the machine is. In two of three measurements, it is 0.11 %.
const SLOWER_BLOCKS = 10;
const MEASUREMENTS = 3; // at most
const PAIRS = { hot: 250, first: 40, unknown: 40 }; // visits to each node in one block
// A new node is a third slower until the runtime has compiled the code of a visit for the last time. In a test, that
// took 4,500 visits.
const WARM_UP = { hot: 6000, first: 500, unknown: 500 };

export const quantile = (values, share) => {
  const sorted = [...values].sort((a, b) => a - b);
  const position = (sorted.length - 1) * share;
  const lower = sorted[Math.floor(position)];
  return lower + (sorted[Math.ceil(position)] - lower) * (position % 1);
};

const fail = (message) => {
  throw new Error(message);
};

/**
 * The changes in accepted.json that count for this base. A mistake in the file is always an error: a text in the place
 * of a number would switch off a limit.
 */
export function acceptedFor(file, version) {
  const wrong = (what) => fail(`accepted.json: ${what}`);
  const { base, reason, time = 0, ...kinds } = file;
  const numbers = { time };
  for (const [kind, costs] of Object.entries(kinds)) {
    if (!KINDS.includes(kind)) wrong(`"${kind}" is not known`);
    for (const [name, more] of Object.entries(costs)) {
      if (!COSTS.includes(name)) wrong(`"${kind}.${name}" is not known`);
      numbers[`${kind}.${name}`] = more;
    }
  }
  for (const [name, more] of Object.entries(numbers)) {
    if (!Number.isFinite(more) || more < 0) wrong(`"${name}" is not a number of 0 or more`);
  }
  if (!/^(none|\d+\.\d+\.\d+(-[0-9A-Za-z.]+)?)$/.test(base)) wrong('"base" is not a version, and not "none"');
  if (base !== 'none' && !reason) wrong('"reason" is missing');
  return base === version ? file : {};
}

/** What a visit to the head may cost at most, and how much longer than the base it may take. */
function permitted(kind, base, accepted) {
  const more = accepted[kind] ?? {};
  return {
    valkey: base.valkey + LIMITS.valkey[kind] + (more.valkey ?? 0),
    postgres: base.postgres + LIMITS.postgres[kind] + (more.postgres ?? 0),
    allocated: base.allocated * (1 + LIMITS.allocated) + (more.allocated ?? 0),
    time: 1 + LIMITS.time + (accepted.time ?? 0),
  };
}

/** In how many blocks the head took longer than it may. */
const slowerBlocks = (blocks, time, most) =>
  blocks.filter(({ base, head }) => head[time] / base[time] > most.time).length;

/**
 * The findings of one measurement, such as "hot valkey". The measurement must be complete, because a gate that did not
 * measure must not pass.
 */
export function judge(measured, accepted = {}) {
  const findings = [];
  for (const kind of KINDS) {
    const { base, head, blocks } = measured[kind];
    for (const name of COSTS) {
      if (![base[name], head[name]].every(Number.isFinite)) fail(`no value for ${kind} ${name}`);
      // The first visit of a link needs both stores. If one of them shows nothing, its counter is the wrong one.
      if (kind === 'first' && !(base[name] >= 1 && head[name] >= 1)) {
        fail(`the counter for ${kind} ${name} does not count`);
      }
    }
    const complete = ({ base: from, head: to }) => Object.keys(TIMES).every((time) => from[time] > 0 && to[time] > 0);
    if (blocks.length !== BLOCKS || !blocks.every(complete)) fail(`incomplete blocks of ${kind} visits`);

    const most = permitted(kind, base, accepted);
    const names = [
      ...COSTS.filter((name) => head[name] > most[name]),
      ...Object.keys(TIMES).filter((time) => slowerBlocks(blocks, time, most) >= SLOWER_BLOCKS),
    ];
    findings.push(...names.map((name) => `${kind} ${name}`));
  }
  return findings;
}

/** Measures twice, and once more when the two do not agree. A regression is what two measurements found. */
export async function compare(measure, accepted) {
  const measurements = [];
  const found = {}; // how many measurements have a finding
  do {
    const measured = await measure();
    const findings = judge(measured, accepted);
    measurements.push({ findings, ...measured });
    for (const finding of findings) found[finding] = (found[finding] ?? 0) + 1;
  } while (measurements.length < 2 || (measurements.length < MEASUREMENTS && Object.values(found).includes(1)));
  return { measurements, regressions: Object.keys(found).filter((finding) => found[finding] > 1) };
}

const docker = (...args) =>
  execFileSync('docker', args, { encoding: 'utf8', stdio: ['ignore', 'pipe', 'inherit'], timeout: 60_000 });
const random = (count) => Math.floor(Math.random() * count);

const BROWSER =
  'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36';

class EdgeNode {
  constructor(name, options) {
    const option = (part) => options[`${name}-${part}`] || fail(`--${name}-${part} is missing`);
    this.name = name;
    this.url = new URL(option('url'));
    this.valkey = option('valkey');
    this.postgres = option('postgres');
    // Valkey shows the address of the client for each connection.
    const addresses = '{{range .NetworkSettings.Networks}}{{.IPAddress}} {{end}}';
    this.addresses = docker('inspect', '--format', addresses, option('edge')).trim().split(' ');
    const { host, hot, all } = JSON.parse(readFileSync(option('corpus'), 'utf8'));
    this.host = host;
    this.hot = hot;
    this.cold = all.filter((slug) => !this.hot.includes(slug));
    // Each first visit takes a link. A third measurement is rare, so a lack of links must show at once.
    const needed = WARM_UP.first + MEASUREMENTS * BLOCKS * PAIRS.first;
    if (this.cold.length < needed) fail(`${name} has ${this.cold.length} links for ${needed} first visits`);
    this.unknown = 0;
    this.agent = new http.Agent({ keepAlive: true, maxSockets: 1 });
  }

  get(path, headers = {}) {
    return new Promise((resolve, reject) => {
      const { hostname: host, port } = this.url;
      const started = performance.now();
      const request = http.get({ host, port, path, headers, agent: this.agent, timeout: 10_000 }, (response) => {
        let body = '';
        response.setEncoding('utf8');
        response.on('data', (part) => (body += part));
        response.on('end', () => resolve({ status: response.statusCode, body, ms: performance.now() - started }));
        response.on('error', reject);
      });
      request.on('timeout', () => request.destroy(new Error(`${this.name} did not answer ${path} in 10 s`)));
      request.on('error', reject);
    });
  }

  /** Makes one visit and returns its time in milliseconds. */
  async visit(kind) {
    const [slug, expected] =
      kind === 'hot' ? [this.hot[random(this.hot.length)], 302]
      : kind === 'first' ? [this.cold.splice(random(this.cold.length), 1)[0], 302]
      : [`zz${Date.now().toString(36)}${this.unknown++}`, 404];
    const { status, ms } = await this.get(`/${slug}`, {
      Host: this.host,
      'User-Agent': BROWSER,
      Accept: 'text/html',
      // One of 4.6 million /24 networks. None of them is private or reserved.
      'X-Forwarded-For': `${20 + random(70)}.${random(256)}.${random(256)}.7`,
    });
    if (status !== expected) fail(`${this.name} answered ${status} and not ${expected} to /${slug} (${kind})`);
    return ms;
  }

  /** What the node has used since its start. */
  async counters() {
    const metrics = await this.get('/metrics');
    const allocated = /^dotnet_gc_heap_total_allocated_total(?:\{[^}]*\})? (\S+)/m.exec(metrics.body);
    const connections = docker('exec', this.valkey, 'sh', '-c', 'REDISCLI_AUTH=$VALKEY_PASSWORD valkey-cli client list')
      .split('\n')
      .filter((line) => this.addresses.some((address) => line.includes(` addr=${address}:`)));
    const query = 'SELECT sum(seq_scan + coalesce(idx_scan, 0)) FROM pg_stat_user_tables';
    const scans = docker(
      'exec', this.postgres, 'sh', '-c', `psql -U "$POSTGRES_USER" -d "$POSTGRES_DB" -Atc "${query}"`,
    );
    return {
      // A connection counts its own commands. A new one starts at zero, so both measurements must see the same ones.
      connections: connections.map((line) => /^id=(\d+)/.exec(line)?.[1]).sort().join(' '),
      valkey: connections.reduce((sum, line) => sum + Number(/ tot-cmds=(\d+)/.exec(line)?.[1]), 0),
      postgres: Number.parseInt(scans, 10),
      allocated: Number(allocated?.[1]),
    };
  }
}

/**
 * Visits both nodes and returns the cost and the times of each kind of visit. The pause comes before each look at the
 * counters, because an idle connection of PostgreSQL reports its scans after 10 s.
 */
export async function measure(nodes, pause = 12_000) {
  const counters = async () => {
    await sleep(pause);
    const both = {};
    for (const node of nodes) both[node.name] = await node.counters();
    return both;
  };

  const measured = {};
  let before = await counters();
  for (const kind of KINDS) {
    const blocks = [];
    for (let block = 0; block < BLOCKS; block++) {
      const times = { base: [], head: [] };
      for (let pair = 0; pair < PAIRS[kind]; pair++) {
        for (const node of random(2) ? nodes : [...nodes].reverse()) times[node.name].push(await node.visit(kind));
      }
      const of = (values) =>
        Object.fromEntries(Object.entries(TIMES).map(([time, share]) => [time, quantile(values, share)]));
      blocks.push({ base: of(times.base), head: of(times.head) });
    }

    const after = await counters();
    const cost = (name) => {
      const [from, to] = [before[name], after[name]];
      if (!from.connections || from.connections !== to.connections) {
        fail(`${name} has no connection to Valkey, or a new one`);
      }
      return Object.fromEntries(COSTS.map((what) => [what, (to[what] - from[what]) / (BLOCKS * PAIRS[kind])]));
    };
    measured[kind] = { base: cost('base'), head: cost('head'), blocks };
    before = after;
  }
  return measured;
}

const TITLES = {
  hot: 'Short link in the memory of the edge node',
  first: 'First visit of a short link',
  unknown: 'Unknown slug',
  valkey: 'commands in Valkey',
  postgres: 'scans in PostgreSQL',
  allocated: 'allocated bytes',
  median: 'median of the time (ms)',
  p95: 'p95 of the time (ms)',
};

/** The result as Markdown, for the summary of a workflow run and for the release notes. */
export function report(version, { measurements, regressions }, accepted) {
  const numbers = (kind, name) => {
    // The last measurement. But a finding has the numbers of a measurement that found it.
    const shown = measurements.findLast(({ findings }) => findings.includes(`${kind} ${name}`)) ?? measurements.at(-1);
    const { base, head, blocks } = shown[kind];
    const most = permitted(kind, base, accepted);
    if (!(name in TIMES)) {
      return [base, head, most].map((side) => side[name].toFixed(name === 'allocated' ? 0 : 2));
    }
    const [from, to] = ['base', 'head'].map((side) => quantile(blocks.map((block) => block[side][name]), 0.5));
    const slower = measurements.map((measured) => slowerBlocks(measured[kind].blocks, name, most));
    const limit = `${(from * most.time).toFixed(3)}, slower in ${slower.join(', ')} of ${BLOCKS} blocks`;
    return [from.toFixed(3), to.toFixed(3), limit];
  };
  const rows = KINDS.flatMap((kind) =>
    [...COSTS, ...Object.keys(TIMES)].map(
      (name) => `| ${[TITLES[kind], TITLES[name], ...numbers(kind, name)].join(' | ')} |`,
    ),
  );
  const list = (findings) =>
    findings.map((finding) => finding.split(' ').map((part) => TITLES[part]).join(', ')).join('; ');
  const all = new Set(measurements.flatMap(({ findings }) => findings));
  const once = [...all].filter((finding) => !regressions.includes(finding));
  return [
    regressions.length
      ? `**Regression** against ${version}: ${list(regressions)}.`
      : `No regression against ${version}.`,
    ...(once.length
      ? ['', `Only one of ${measurements.length} measurements found this, so it is not a regression: ${list(once)}.`]
      : []),
    '',
    `| Visit | For each visit | ${version} | This version | At most |`,
    '| :--- | :--- | ---: | ---: | :--- |',
    ...rows,
    '',
    `There were ${measurements.length} measurements with ${BLOCKS} blocks of visits each. A slower time counts when it ` +
      `shows in ${SLOWER_BLOCKS} of the ${BLOCKS} blocks. A regression is what two measurements found.`,
    ...(accepted.reason ? ['', `Accepted in tests/load/accepted.json: ${accepted.reason}`] : []),
    '',
  ].join('\n');
}

async function main() {
  const parts = ['url', 'edge', 'valkey', 'postgres', 'corpus'];
  const names = ['version', 'out', ...parts.map((part) => `base-${part}`), ...parts.map((part) => `head-${part}`)];
  const { values: options } = parseArgs({
    options: Object.fromEntries(names.map((name) => [name, { type: 'string' }])),
  });
  const version = options.version || fail('--version is missing');
  const out = options.out || fail('--out is missing');
  const accepted = acceptedFor(JSON.parse(readFileSync(new URL('accepted.json', import.meta.url), 'utf8')), version);
  const nodes = [new EdgeNode('base', options), new EdgeNode('head', options)];

  for (const kind of KINDS) {
    for (let i = 0; i < WARM_UP[kind]; i++) for (const node of nodes) await node.visit(kind);
  }
  const result = await compare(() => measure(nodes), accepted);
  for (const node of nodes) node.agent.destroy();

  const text = report(version, result, accepted);
  console.log(text);
  mkdirSync(out, { recursive: true });
  writeFileSync(`${out}/compare.md`, text);
  writeFileSync(`${out}/compare.json`, `${JSON.stringify({ version, accepted, ...result }, null, 2)}\n`);
  return result.regressions.length ? 1 : 0;
}

if (process.argv[1] && realpathSync(process.argv[1]) === fileURLToPath(import.meta.url)) {
  main().then(
    (status) => process.exit(status),
    (error) => {
      console.error(`compare: ${error.message}`);
      process.exit(2);
    },
  );
}
