// Global usings for the control-plane persistence project.
//
// Kyberware.Domain.Entities.AppDomain collides with System.AppDomain, which ImplicitUsings imports
// everywhere. The alias below resolves it once, project wide, instead of forcing every file that
// touches the join table to write the fully qualified name.

global using System.Globalization;
global using Kyberware.Domain.Contracts;
global using Kyberware.Domain.Entities;
global using Kyberware.Persistence.Paging;
global using Kyberware.Persistence.Tenancy;
global using Microsoft.EntityFrameworkCore;
global using Microsoft.EntityFrameworkCore.Metadata.Builders;
global using AppDomainEntity = Kyberware.Domain.Entities.AppDomain;
