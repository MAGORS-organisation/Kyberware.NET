// Global usings for the shared kernel.
//
// The BCL namespaces below are the ones that appear in the binding contract itself:
// ReadOnlyDictionary<,>.Empty as the default for every dictionary property, InvariantCulture for
// every parse and format, and System.Text.Json for the serialization section.
//
// The Kyberware.Domain.* namespaces are imported project wide on purpose. The kernel is one contract cut
// into folders, not a set of layers, and the folders reference each other freely: a routing rule
// speaks about a ClientContext, a link snapshot about a ConsentMode, the serialization context
// about all of them. Importing them here keeps that from turning into a wall of using directives
// in every file and removes a whole class of cross slice compile errors.

global using System.Collections.ObjectModel;
global using System.Globalization;
global using System.Text.Json;
global using System.Text.Json.Serialization;

global using Kyberware.Domain.Abuse;
global using Kyberware.Domain.Analytics;
global using Kyberware.Domain.Attribution;
global using Kyberware.Domain.Clients;
global using Kyberware.Domain.Contracts;
global using Kyberware.Domain.Crypto;
global using Kyberware.Domain.Entities;
global using Kyberware.Domain.Links;
global using Kyberware.Domain.Ports;
global using Kyberware.Domain.Primitives;
global using Kyberware.Domain.Privacy;
global using Kyberware.Domain.Routing;
global using Kyberware.Domain.Serialization;
global using Kyberware.Domain.WellKnown;
