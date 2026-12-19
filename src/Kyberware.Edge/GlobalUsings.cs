// Global usings for the edge data plane.
//
// Only namespaces that genuinely appear in nearly every file live here: the invariant culture that
// every parse and format must use, and the shared kernel folders whose types
// the resolve pipeline speaks in from end to end — a request is classified into a ClientContext,
// gated into a ConsentDecision, routed into a RoutingDecision and recorded as a ClickEvent.

global using System.Globalization;

global using Kyberware.Domain.Analytics;
global using Kyberware.Domain.Clients;
global using Kyberware.Domain.Contracts;
global using Kyberware.Domain.Crypto;
global using Kyberware.Domain.Links;
global using Kyberware.Domain.Ports;
global using Kyberware.Domain.Primitives;
global using Kyberware.Domain.Privacy;
global using Kyberware.Domain.Routing;
