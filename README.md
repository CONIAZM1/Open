# SafetyNational.Pathfinders.Avro

SafetyNational.Pathfinders.Avro is a .NET contract repository with a working binary HTTP exchange. A console sends an `InvoiceCreated` record to an ASP.NET Core API. The API reads the invoice using its own version of the contract, records a synthetic payment decision and returns a binary `PaymentRecorded` receipt. The applications use the local contracts project by default, or the published **SafetyNational.Pathfinders.Avro.Contracts** NuGet package in package mode.

```mermaid
flowchart LR
    S["Git tag · two .avsc files"] --> A["GitHub Actions · validate, generate, compile and pack"]
    A --> P["GitHub Packages · SafetyNational.Pathfinders.Avro.Contracts"]
    P --> C["Console · exact NuGet pin"]
    P --> W["API · exact NuGet pin"]
    C -->|"InvoiceCreated · Avro binary"| W
    W -->|"PaymentRecorded · Avro binary"| C
```

## Run the exchange

Open [SafetyNational.Pathfinders.Avro.Demo.sln](samples/SafetyNational.Pathfinders.Avro.Demo.sln) in Visual Studio 2026 to run the console, API and shared wire adapter, or use two terminals in the repository root with the .NET 10 SDK and ASP.NET Core 10 runtime. By default the samples reference the local contracts project, so the renamed NuGet package need not be published to build or run them. Use [SafetyNational.Pathfinders.Avro.sln](SafetyNational.Pathfinders.Avro.sln) when working on the generator or the contracts library itself.

1. Restore the solution (`dotnet restore samples/SafetyNational.Pathfinders.Avro.Demo.sln`). Other dependencies are restored from nuget.org.
2. Start the API and leave it running.

   ```shell
   dotnet run --project samples/Api/SafetyNational.Pathfinders.Avro.Api.csproj
   ```

3. In the second terminal, start the console. In Visual Studio, start **SafetyNational.Pathfinders.Avro.Api**, then right-click **SafetyNational.Pathfinders.Avro.Console** and choose **Debug → Start New Instance**.

   ```shell
   dotnet run --project samples/Console/SafetyNational.Pathfinders.Avro.Console.csproj -- http://localhost:5080
   ```

The console prints the loaded contract assembly version and CLR properties, the length and four-byte magic of each body, the server's reader version and the decoded receipt for `INV-1042`. In local project mode the assembly version need not match the NuGet pin. The observation point in the debugger is [RecordPaymentAsync](samples/Api/Program.cs), just after the invoice is decoded. All payment data in this project is synthetic.

### Use the published package

After publication, set the MSBuild property `UsePublishedContracts=true` for restore, build and run to use the exact version in [Directory.Packages.props](samples/Directory.Packages.props) instead of the local project. For example, use `dotnet run --project samples/Api/SafetyNational.Pathfinders.Avro.Api.csproj -p:UsePublishedContracts=true` and the equivalent command for the console. Restore again when switching modes. To use package mode in Visual Studio, set the `UsePublishedContracts` environment variable to `true` before starting Visual Studio and restore the solution. [NuGet.config](NuGet.config) maps the package to the GitHub feed for `CONIAZM1`; supply credentials authorized for package reads.

### Restore from the public release asset

After the first release of the renamed package, each release attaches the same `.nupkg` that the workflow publishes to GitHub Packages. To restore without feed credentials, download the version pinned in `samples/Directory.Packages.props` and restore the other libraries from nuget.org. The following PowerShell session enables package mode for restore and subsequent commands.

```powershell
$env:UsePublishedContracts = 'true'
$feed = (New-Item -Force -ItemType Directory artifacts/feed).FullName
foreach ($version in '1.3.0') {
    $file = "SafetyNational.Pathfinders.Avro.Contracts.$version.nupkg"
    $url = "https://github.com/CONIAZM1/SafetyNational.Pathfinders.Avro/releases/download/v$version/$file"
    Invoke-WebRequest $url -OutFile (Join-Path $feed $file)
}
$config = Join-Path $feed 'demo.config'
$localSource = [System.Security.SecurityElement]::Escape($feed)
@"
<configuration>
  <packageSources><clear/><add key="demo" value="$localSource"/><add key="nuget.org" value="https://api.nuget.org/v3/index.json"/></packageSources>
  <packageSourceMapping>
    <packageSource key="demo"><package pattern="SafetyNational.Pathfinders.Avro.Contracts"/></packageSource>
    <packageSource key="nuget.org"><package pattern="*"/></packageSource>
  </packageSourceMapping>
</configuration>
"@ | Set-Content -Encoding utf8 $config
dotnet restore samples/SafetyNational.Pathfinders.Avro.Demo.sln --configfile $config
dotnet package list --project samples/Console/SafetyNational.Pathfinders.Avro.Console.csproj --outdated --config $config --no-restore
```

The discovery command reports the requested, resolved and latest available versions. Use `dotnet run --no-restore` with each project above after this restore. Once both apps are built, their exchange runs with GitHub and the NuGet feed offline.

## Publish a contract set

Each stable tag versions the **entire set** in [schemas/](schemas). The .NET package contains the generated POCOs, their IntelliSense documentation and the original schemas as embedded resources. Its public DLL has no Avro dependency. The [wire adapter](samples/Wire/ContractMessage.cs) uses Apache Avro at the transport boundary.

The renamed package, CLR types and Avro record names are different from the provisional ones; existing consumers and serialized data are not automatically compatible. Publish the new package before restoring the samples from GitHub Packages. The first release must match the sample pin, or the pin must be updated to a version already published in the new lineage. The verifier ignores pre-migration tags. If the migrated Git history already contains the pinned tag, choose an unused version and update the pin before the first release. Repository URLs and the GitHub feed currently assume the `CONIAZM1` owner; update them if the destination has a different owner.

1. Edit a schema on a branch. The generator supports top-level records with primitive fields and optional null-first primitive unions. Run the [compiler](tools/SafetyNational.Pathfinders.Avro.ContractCompiler/Program.cs) locally with `dotnet run --project tools/SafetyNational.Pathfinders.Avro.ContractCompiler -- validate schemas`.
2. Open a pull request. The [workflow](.github/workflows/contracts.yml) checks the schema set, builds the package, checks the public .NET API against the baseline, restores the samples from the candidate or released package, and exercises the binary exchange. A new reader must be able to read data produced by the previous release on the same major line. The .NET check also catches a public property removal that an Avro reader could otherwise tolerate.
3. Merge the reviewed commit into `main`. Create a new stable Git tag such as `v1.3.0` on that commit and push it. The tag workflow verifies the package, publishes those bytes to GitHub Packages and attaches the package to a [GitHub Release](https://github.com/CONIAZM1/SafetyNational.Pathfinders.Avro/releases). GitHub Actions uses its repository token for publication.
4. Keep previous tags and packages available. An individual application can continue to restore its exact version. Propose a new major line when existing consumers would have to change their code or the compatibility policy.

## Show discovery and adoption

The console and API share the sample's checked-in pin in [Directory.Packages.props](samples/Directory.Packages.props). Each executable receives its own DLL at publish time and can be deployed independently.

After publishing multiple versions under the new package name, run [Discover contract updates](.github/workflows/discovery.yml) on `main` to query the published NuGet feed. The run summary shows requested, resolved and latest versions. [Dependabot](.github/dependabot.yml) also checks weekly and can propose an update.

To verify mixed deployments, run `pwsh -File ./eng/Verify.ps1` from a clone with the new release tags. The verifier builds separate deployments, sends each writer to each reader, and checks the binary receipts using a temporary NuGet feed and cache. To adopt a newer release, update the exact pin on a consumer branch, restore, rebuild and run both apps.

## What travels over HTTP?

`POST /invoices` uses `application/avro-binary` in both directions. Each body is a single-record, uncompressed **Avro Object Container File**. Its magic is `4F 62 6A 01`. The header includes the writer's schema in Avro's standard JSON schema notation. The **record values** inside the data block use Avro binary encoding. The reader uses the writer's schema from the message and its own schema from the installed package to resolve differences.

A self-contained header makes the two versions interoperable without a live schema lookup. It adds overhead for a single small invoice. This example demonstrates typed binary interoperability and schema evolution; measure representative batches before making bandwidth claims. The endpoint rejects JSON with HTTP 415 and malformed containers with HTTP 400. [Apache Avro file format](https://avro.apache.org/docs/1.12.0/specification/#object-container-files) · [GitHub Packages for NuGet](https://docs.github.com/en/packages/working-with-a-github-packages-registry/working-with-the-nuget-registry)
