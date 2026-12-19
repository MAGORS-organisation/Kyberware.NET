// Global usings for the hot-path persistence module.
//
// Only namespaces that genuinely appear in almost every file live here: the invariant culture that
// every parse and format must use, the Npgsql surface every query and every
// COPY writer touches, and the shared kernel folders this module implements ports from.

global using System.Collections.ObjectModel;
global using System.Globalization;
global using System.Text.Json;

global using Kyberware.Domain.Analytics;
global using Kyberware.Domain.Crypto;
global using Kyberware.Domain.Links;
global using Kyberware.Domain.Ports;
global using Kyberware.Domain.Primitives;
global using Kyberware.Domain.Privacy;
global using Kyberware.Domain.Serialization;
global using Kyberware.Domain.WellKnown;

global using Npgsql;

global using NpgsqlTypes;
