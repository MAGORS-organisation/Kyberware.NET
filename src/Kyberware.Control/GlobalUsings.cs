// Global usings for the control plane.
//
// The three groups below are the ones that appear in practically every file of this project:
// the shared kernel (which is one contract cut into folders, so its namespaces travel together),
// the persistence module the control plane is written against, and the two BCL namespaces the
// coding standard mandates — InvariantCulture for every parse and format and
// System.Text.Json for the source-generated serialization contexts.
//
// Kyberware.Domain.Entities.AppDomain collides with System.AppDomain, which ImplicitUsings imports
// everywhere; the alias resolves it once for the whole project instead of in every file that
// touches the join table.

global using System.Globalization;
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
global using Kyberware.Persistence;
global using Kyberware.Persistence.Paging;
global using Kyberware.Persistence.Repositories;
global using Kyberware.Persistence.Tenancy;
global using AppDomainEntity = Kyberware.Domain.Entities.AppDomain;
global using AppEntity = Kyberware.Domain.Entities.App;
// Kyberware.Domain.Attribution.MatchType collides with System.IO.MatchType, which ImplicitUsings imports
// everywhere. The alias keeps the plain name meaning the domain enumeration across the project,
// exactly as AppDomainEntity does for the join table above.
global using MatchType = Kyberware.Domain.Attribution.MatchType;
