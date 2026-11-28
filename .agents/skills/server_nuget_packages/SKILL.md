---
name: server_nuget_packages
description: Guidelines for managing NuGet package references in the .NET projects of this repository (GnollHackServer.Data, MobileGnollHackLogger, Overseer, Overseer.Tests, MobileGnollHackLogger.Tests). Covers where the shared packages are declared, how to trace and fix a NuGet vulnerability warning (NU1901-NU1904) that a transitive dependency causes, how a deliberate direct reference overrides a vulnerable transitive version, the record of the System.Security.Cryptography.Pkcs pin that was removed and when to restore it, and the references that were removed as unused. Read before adding, upgrading, removing, restoring or questioning a PackageReference, and whenever a build reports a NuGet audit warning.
---

# NuGet Packages in the .NET Projects

The solution `MobileGnollHackLogger.slnx` holds five .NET projects, all targeting the same
`net11.0` framework: `GnollHackServer.Data` (the EF Core data layer), `MobileGnollHackLogger`
(the Razor Pages site), `Overseer` (the ASP.NET Core API with the Angular client),
`Overseer.Tests` and `MobileGnollHackLogger.Tests`. There is no `Directory.Packages.props` and no
central package management: each `.csproj` lists its own `PackageReference`s with explicit
versions. The other four projects reference `GnollHackServer.Data`, directly or through another
project, so a package it references, directly or transitively, reaches all five.

## Conventions

- **Versions live in the `.csproj` files**, nothing else. Never hardcode a package version in a
  skill, a plan or a document; name the project file instead. The versions quoted in this skill
  are the ones at the time of writing and are given only so the reasoning can be checked.
- **The EF Core and ASP.NET Core packages move together** to the same `11.0.x` patch version in
  every project. Upgrade them as a set.
- **Keep the build at zero warnings.** NuGet audit warnings (`NU1901`–`NU1904`) are build
  warnings this repository does not tolerate, so a vulnerable package is fixed, not suppressed.
  Do not add `NoWarn` or `NuGetAuditLevel` to hide one.
- **`Microsoft.VisualStudio.Web.CodeGeneration.Design` is not referenced.** It is a design-time
  package for Visual Studio's *Add → New Scaffolded Item*, and Visual Studio adds it when someone
  scaffolds. Its 10.0.x releases require exact `Humanizer` 2.14.1 and Roslyn 5.0.0 versions, which
  conflict with EF Core Design 11 (`NU1608`, and `MSB3277` in `MobileGnollHackLogger.Tests`), and it
  leaks Roslyn and MSBuild into the website so that stray IDE auto-imports
  (`using Microsoft.CodeAnalysis…`, `using Microsoft.Build…`) compile. Remove a reference that
  scaffolding added, together with any such `using`, unless the package then resolves without
  warnings.
- **Removed as unused** (2026-11-28): `NuGet.Packaging` and `NuGet.Protocol` and
  `Microsoft.AspNetCore.Components.QuickGrid.EntityFrameworkAdapter` (website), `Newtonsoft.Json`
  (data) and `coverlet.collector` (Overseer tests). Nothing in the repository used them. Do not
  restore one without a use for it.

## The .NET SDK Pin

The repository-root `global.json` pins the .NET SDK with `rollForward: latestPatch` and
`allowPrerelease: false`.

- **Why it exists.** Without a pin, `dotnet` selects the newest SDK installed on the machine, so a
  `net11.0` solution could be built by a newer major version or a prerelease.
- **Moving to a new feature band** is a deliberate edit of `version`. Security patches within the
  band need no repository edit, because `latestPatch` selects them once they are installed.
- **The `test` entry must stay.** Every `dotnet test` command depends on it; see the
  `testing-guidelines` skill § 1a.
- **Runtime security fixes reach production through the server's Hosting Bundle.** The publish
  profiles are framework-dependent, so upgrading the `11.0.x` package set does not deliver a fix in
  the runtime itself. Install the matching Hosting Bundle on each server as well.

## Lucene.NET

- **The three Lucene packages in `Overseer/Overseer.csproj` move together**, always to the same
  version.
- **A Lucene upgrade can change what `wiki_search` and `nethack_wiki_search` return.** Check one by
  comparing tokens, ranks and scores between the two versions over the real corpora.

## Tracing a NuGet Audit Warning

A `NU1902` (moderate) or `NU1903` (high) warning names a package and an advisory URL. The
package is usually **not** referenced directly. Find who brings it in, from the repository root:

```bash
dotnet nuget why GnollHackServer.Data/GnollHackServer.Data.csproj <PackageId>
```

Then open the advisory it links (`https://github.com/advisories/GHSA-...`) and read the
*patched versions* per major line. Fix it in this order:

1. **Upgrade the direct package** that pulls it in, if a release exists whose own dependency is
   already a patched version. Check with the package's `.nuspec` on nuget.org
   (`https://api.nuget.org/v3-flatcontainer/<id>/<version>/<id>.nuspec`), looking at the
   dependency group of the project's target framework.
2. **Otherwise add a direct `PackageReference`** to the vulnerable package at a patched version,
   in the project nearest the root of the dependency chain, usually `GnollHackServer.Data`.
   NuGet's nearest-wins rule makes the direct reference override the transitive one, and the
   referencing projects inherit it, so one project file is enough. Put a one-line comment above it
   saying what it overrides and why, and record it under *Deliberate Pins* below so the next
   reader does not "clean it up".
3. **Verify**, from the repository root, that the warning is gone and the version resolved:
   ```bash
   dotnet build MobileGnollHackLogger.slnx
   ```
   ```bash
   dotnet nuget why GnollHackServer.Data/GnollHackServer.Data.csproj <PackageId>
   ```

## Deliberate Pins

Direct references that exist only to override a transitive version. Each one can be removed
again once the package that pulls in the vulnerable version depends on a patched one itself;
check that with step 1 above before removing. None at present.

### `System.Security.Cryptography.Pkcs` in `GnollHackServer.Data` (removed)

- **Why it exists.** `Microsoft.EntityFrameworkCore.SqlServer` depends on
  `Microsoft.Data.SqlClient`, whose `net9.0` dependency group (the one a `net10.0` or `net11.0` project
  resolves) pins `System.Security.Cryptography.Pkcs` to a `9.0.x` version that two .NET
  denial-of-service advisories cover, `GHSA-2fmv-rv2c-59x7` (moderate, CVE-2026-70162) and
  `GHSA-846f-f764-76mx` (high, CVE-2026-84008). Every project in the solution then reported
  `NU1902` and `NU1903` on each build.
- **Why upgrading SqlClient did not fix it** (as of 2026-10-14). The newest
  `Microsoft.Data.SqlClient` release at the time, 7.1.1, still pinned Pkcs 9.0.18, inside the
  vulnerable range (`<= 9.0.20`), so no SqlClient upgrade removed the warning.
- **What was done.** A direct `PackageReference` to `System.Security.Cryptography.Pkcs` at the
  first patched `10.0.x` version was added to `GnollHackServer.Data.csproj`, with a comment
  above it. `Overseer`, `MobileGnollHackLogger` and `Overseer.Tests` inherit it through their
  project reference and needed no change. The build went to zero warnings and
  `dotnet nuget why` shows the `10.0.x` version resolving in every project.
- **Status on .NET 11** (as of 2026-11-11). `Microsoft.EntityFrameworkCore.SqlServer` 11.0.0
  depends on `System.Security.Cryptography.Pkcs` 10.0.13 directly, the first patched `10.0.x`
  version of both advisories, while `Microsoft.Data.SqlClient` 7.1.1 still names 9.0.18 for
  `net9.0`. The direct reference therefore no longer decides whether the build is clean. It was
  kept and moved to `11.0.0` with the framework upgrade, so the package tracks the framework line
  like the rest of the set.
- **Removed** (2026-11-28). The reference and its comment were deleted from
  `GnollHackServer.Data.csproj` after `dotnet nuget why` showed a patched version (EF Core's own
  `10.0.x` floor) resolving without it and the solution still built with zero warnings. Nothing
  changes at run time: `System.Security.Cryptography.Pkcs.dll` is part of the ASP.NET Core shared
  framework, which every project references, and the hosts load the framework's copy. **If `NU1902`
  or `NU1903` returns for this package, add the reference back as it was**, with its comment, at
  the patched version the advisory names.
