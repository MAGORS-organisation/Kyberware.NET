using Kyberware.IntegrationTests.Infrastructure;

using Xunit.Sdk;
using Xunit.v3;

// One PostgreSQL 19 and one Valkey 8 for the whole assembly. The fixture applies the
// InitialSchema migration to a template database; each test copies it.
[assembly: AssemblyFixture(typeof(KyberwareInfrastructureFixture))]

// Serial. These tests share two containers, two of them take a database server away on purpose to
// assert the behaviour under a dependency outage, and several assert on process-wide state — the bounded click
// event channel, its drop counter, and the shadow ban budget. Running them in parallel would make
// each of those a coin toss.
[assembly: Parallelization(Mode = ParallelMode.None)]
