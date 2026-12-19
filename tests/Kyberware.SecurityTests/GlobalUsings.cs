// Global usings for the security tests.
//
// These tests are adversarial: they build hostile inputs, drive the two hosts with them and assert on
// what came back. The namespaces below are the ones that appear in almost every file — the shared
// kernel's policies and contracts, the harness, and the assertion framework.

global using System.Globalization;
global using System.Net;
global using System.Net.Http;

global using Kyberware.Domain.Abuse;
global using Kyberware.Domain.Clients;
global using Kyberware.Domain.Links;
global using Kyberware.Domain.Ports;
global using Kyberware.Domain.Primitives;
global using Kyberware.Domain.Privacy;
global using Kyberware.Domain.Routing;
global using Kyberware.Domain.Serialization;
global using Kyberware.SecurityTests.Infrastructure;

global using Xunit;
