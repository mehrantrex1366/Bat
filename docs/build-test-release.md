# Build, test, release

## Prerequisites
- Stable .NET SDK 10.0.404 or later within .NET 10 (`global.json` uses `rollForward: latestFeature` and selects Microsoft.Testing.Platform).
- Visual Studio on Windows only for `Bat.SqlClrAssembly.sqlproj` (SSDT).

## Build
```bash
dotnet build Bat.NoSql.slnf -c Release -p:GeneratePackageOnBuild=false
```
`Bat.NoSql.slnf` = every project in `Bat.sln` except the SQL CLR project. Building `Bat.sln` with the dotnet CLI fails
on that project (`MSB4278 ... SSDT ... targets`) — expected. If you add a project to `Bat.sln`, add it to `Bat.NoSql.slnf` too.
Build the full solution, including the SQL CLR DACPAC, from a Visual Studio Developer Command Prompt with SSDT on Windows.

```cmd
MSBuild.exe Bat.sln /restore /m /p:Configuration=Release /p:GeneratePackageOnBuild=false
```

Single project: `dotnet build src/Core/Bat.Core/Bat.Core.csproj -c Release -p:GeneratePackageOnBuild=false`.

Expected result: 0 warnings, 0 errors. Bat 10.0.16 pins Microsoft.Bcl.Cryptography for IdentityModel and SqlClient.
Keep the pin until both dependency paths require a patched version. If a new `NU1903` warning appears, pin the patched version in the "Security pins" section of
`Directory.Packages.props` (see [runbook](../Specs/central-package-management/runbook.md)), and check
`dotnet package list --project Bat.NoSql.slnf --vulnerable --include-transitive` after every upgrade.

Net10 uses the 10.x EF Core, BulkExtensions, MockQueryable, Microsoft.Extensions and HybridCache versions to keep
the .NET 10 dependency graph. Swashbuckle stays on 10.x because Bat's public Swagger APIs expose Microsoft.OpenApi 2.x types.

## Build files (Central Package Management)
| File | Holds |
|---|---|
| `Directory.Packages.props` | Every NuGet package version (`<PackageVersion>`). csproj files use `<PackageReference Include="X" />` without a version. |
| `Directory.Build.props` | All projects: `TargetFramework`, `ImplicitUsings`, Source Link / symbols / deterministic settings. |
| `src/Directory.Build.props` | Published packages: shared `Version`, authors, company, copyright, repository, `IsPackable`. |
| `src/Directory.Build.targets` | Published packages: `Bat.png` icon and `readme.md` when the file exists next to the csproj. |

A csproj keeps only what is specific to it (Description, PackageTags, PackageReleaseNotes, references, resources).
Full rules and rationale: [../Specs/central-package-management/](../Specs/central-package-management/README.md).

## Test
```bash
dotnet test Bat.NoSql.slnf -c Release -p:GeneratePackageOnBuild=false
# Or: dotnet test --project tests/Bat.Regression.Tests
```
The xUnit v3 suite runs on Microsoft.Testing.Platform and uses an in-process Kestrel server for HTTP tests.
- `CoreTests.cs` — JSON conventions, shared options, known ciphertexts (data compatibility!), validators, Persian date/time, misc fixes.
- `DataAccessTests.cs` — `BatDbContext` SaveChanges pipeline (EF InMemory), changed-entity helpers, dynamic `OrderBy`, factories, Dapper TVP, memory cache.
- `HttpTests.cs` — `HttpRequestTools` against an in-process Kestrel server (headers, cookies, timeouts, PUT form), `ClientInfo` probe user agents.
- `ClientInfoTests.cs` — User-Agent detection (~80 real user agents: OS, browser, engine, device type, manufacturer/model), client hints, hostile input.

`TestSetup.cs` bypasses HTTP proxy settings for loopback requests.

Set `BAT_TEST_SQLSERVER` to run `SqlServerBulkTests.cs`. It uses a uniquely named database and deletes it after testing
the bulk repository and Dapper. The configured account needs permission to create and drop a database. Without this setting,
the test is skipped and the rest of the suite runs without external services.

Further coverage gaps include the Redis provider/lock, RabbitMQ, SQL CLR deployment, Swagger filters and tag helpers.
For 10.0.1 and 10.0.2 the Redis provider + distributed lock were verified manually against a local `redis-server`, and the RabbitMQ
producer/consumer against a local `rabbitmq-server` (200 concurrent publishes over one connection). Do the same when you
change those parts and describe what you verified.

`src/Test/Bat.Test` is **not** a test project; it is a published helper library for consumers' unit tests.

## Versioning
- All packages share one version: `<Version>` in `src/Directory.Build.props` (currently `10.0.16`).
- Major = .NET major (10). Patch for fixes/perf, minor for new APIs.
- Any change → bump the version there (it applies to **all** packages) + entry in `CHANGELOG.md`.

## Pack / publish
```bash
dotnet pack Bat.NoSql.slnf -c Release -p:ContinuousIntegrationBuild=true -o ./artifacts
```
This produces 12 packages (`.nupkg` + `.snupkg` each): every `src/**` project except the SQL CLR one.
Packages include `Bat.png` and the package `readme.md` (`PackageReadmeFile`) when the project has them; `Bat.Queue` has no
readme and `Bat.Test` has no icon. `ContinuousIntegrationBuild=true` makes the build deterministic (normalized source paths)
for Source Link; don't set it for local debugging builds. Pack from a pushed commit: Source Link points at the current commit.
Expected pack warning: `NU5104` on Bat.Di. It keeps `DryIoc.Microsoft.DependencyInjection` 8.0.0-preview-04 because the stable 8.0.0
requires Microsoft.Extensions.DependencyInjection.Abstractions 11 on .NET 10.
Publishing (NuGet feed and API key) is done by the owner; agents must not publish packages.
Publish only the `.nupkg` files produced by this command. Don't build packages by hand (e.g. NuGet Package Explorer
or an old `.nuspec`): 10.0.12 was published that way with the 10.0.2 DLLs and stale dependencies
(`StackExchange.Redis >= 2.10.1` for a DLL compiled against 3.x → `CS1705` in consumers).
Before pushing, check: `unzip -p artifacts/Bat.Cache.Redis.<ver>.nupkg "*.nuspec"` shows the versions from `Directory.Packages.props`.

## After releasing
Consumers must update **all** Bat packages to the same version (e.g. a service that uses Bat.Cache.Redis and Bat.Http
must not mix 10.0.1 and 10.0.2), otherwise an older Bat.Core may be resolved.
