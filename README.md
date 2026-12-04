# Open

Open is a .NET contract repository with a working binary HTTP exchange. A console sends an `InvoiceCreated` record to an ASP.NET Core API. The API reads the invoice using its own version of the contract, records a synthetic payment decision and returns a binary `PaymentRecorded` receipt. Both applications reference the published **Open.Contracts** NuGet package.

```mermaid
flowchart LR
    S["Git tag · two .avsc files"] --> A["GitHub Actions · validate, generate, compile and pack"]
    A --> P["GitHub Packages · Open.Contracts"]
    P --> C["Console · exact NuGet pin"]
    P --> W["API · exact NuGet pin"]
    C -->|"InvoiceCreated · Avro binary"| W
    W -->|"PaymentRecorded · Avro binary"| C
```

## Run the exchange

Open [Open.Demo.sln](samples/Open.Demo.sln) in Visual Studio 2026 to run the console, API and shared wire adapter, or use two terminals in the repository root with the .NET 10 SDK and ASP.NET Core 10 runtime. In Solution Explorer, expand **Open.Console → Dependencies → Packages** to see the restored `Open.Contracts` package. The **NuGet configuration** solution folder shows the exact version pin and package feed. Use [Open.sln](Open.sln) when working on the generator or the contracts library itself.

1. Restore the package. [NuGet.config](NuGet.config) routes `Open.Contracts` to the GitHub feed for `CONIAZM1`. For a developer restore, supply a GitHub credential authorized for package reads through your usual NuGet credential store. GitHub documents a classic token with `read:packages`. The public release download option below also works from a clean clone.
2. Start the API and leave it running.

   ```shell
   dotnet run --project samples/Api/Open.Api.csproj
   ```

3. In the second terminal, start the console. In Visual Studio, start **Open.Api**, then right-click **Open.Console** and choose **Debug → Start New Instance**.

   ```shell
   dotnet run --project samples/Console/Open.Console.csproj -- http://localhost:5080
   ```

The console prints the package version and CLR properties it actually loaded, the length and four-byte magic of each body, the server's reader version and the decoded receipt for `INV-1042`. The observation point in the debugger is [RecordPaymentAsync](samples/Api/Program.cs), just after the invoice is decoded. All payment data in this project is synthetic.

### Restore from the public release asset

Every release attaches the same `.nupkg` that the workflow publishes to GitHub Packages. For a presentation on a machine with the SDK but no feed credentials, run this from the root in PowerShell. This primes NuGet with the exact release asset and restores the other libraries from nuget.org.

```powershell
$feed = (New-Item -Force -ItemType Directory artifacts/feed).FullName
foreach ($version in '1.0.0', '1.1.0') {
    $file = "Open.Contracts.$version.nupkg"
    $url = "https://github.com/CONIAZM1/Open/releases/download/v$version/$file"
    Invoke-WebRequest $url -OutFile (Join-Path $feed $file)
}
$config = Join-Path $feed 'demo.config'
$localSource = [System.Security.SecurityElement]::Escape($feed)
@"
<configuration>
  <packageSources><clear/><add key="demo" value="$localSource"/><add key="nuget.org" value="https://api.nuget.org/v3/index.json"/></packageSources>
  <packageSourceMapping>
    <packageSource key="demo"><package pattern="Open.Contracts"/></packageSource>
    <packageSource key="nuget.org"><package pattern="*"/></packageSource>
  </packageSourceMapping>
</configuration>
"@ | Set-Content -Encoding utf8 $config
dotnet restore samples/Open.Demo.sln --configfile $config
dotnet package list --project samples/Console/Open.Console.csproj --outdated --config $config --no-restore
```

The discovery command shows `[1.0.0]` requested, `1.0.0` resolved and `1.1.0` available. Use `dotnet run --no-restore` with each project above after this restore. Once both apps are built, their exchange runs with GitHub and the NuGet feed offline.

## Publish a contract set

Each stable tag versions the **entire set** in [schemas/](schemas). The .NET package contains the generated POCOs, their IntelliSense documentation and the original schemas as embedded resources. Its public DLL has no Avro dependency. The [wire adapter](samples/Wire/ContractMessage.cs) uses Apache Avro at the transport boundary.

1. Edit a schema on a branch. The generator supports top-level records with primitive fields and optional null-first primitive unions. Run the [compiler](tools/Open.ContractCompiler/Program.cs) locally with `dotnet run --project tools/Open.ContractCompiler -- validate schemas`.
2. Open a pull request. The [workflow](.github/workflows/contracts.yml) checks the schema set, builds the package, checks the public .NET API against the baseline, restores the samples from the candidate or released package, and exercises the binary exchange. A new reader must be able to read data produced by the previous release on the same major line. The .NET check also catches a public property removal that an Avro reader could otherwise tolerate.
3. Merge the reviewed commit into `main`. Create a new stable Git tag such as `v1.2.0` on that commit and push it. The tag workflow verifies the package, publishes those bytes to GitHub Packages and attaches the package to a [GitHub Release](https://github.com/CONIAZM1/Open/releases). GitHub Actions uses its repository token for publication.
4. Keep previous tags and packages available. An individual application can continue to restore its exact version. Propose a new major line when existing consumers would have to change their code or the compatibility policy.

## Show discovery and adoption

The console and API share the sample's checked-in pin in [Directory.Packages.props](samples/Directory.Packages.props). Each executable receives its own DLL at publish time and can be deployed independently.

For the live demo, open [Dependabot's adoption pull request](https://github.com/CONIAZM1/Open/pull/1). Its one-line diff changes the exact pin from `[1.0.0]` to `[1.1.0]`. Compare the proposed change with the file on `main`. You can also open [Discover contract updates](https://github.com/CONIAZM1/Open/actions/workflows/discovery.yml) and select **Run workflow** on `main` to query the published NuGet feed. The run summary shows requested, resolved and latest versions.

| Demo step | Evidence to show |
| --- | --- |
| Inspect the releases | `v1.0.0` defines three invoice properties. `v1.1.0` adds the optional string `CustomerReference` with an Avro default of `null`. `PaymentRecorded` travels with the same package. |
| Discover the newer package | Run `dotnet package list --project samples/Console/Open.Console.csproj --outdated` with the authenticated GitHub feed. The requested pin is `[1.0.0]` while `1.1.0` is available. [Dependabot](.github/dependabot.yml) also checks weekly and can propose a pull request. |
| Verify mixed deployments | From a clone with the release tags, run `pwsh -File ./eng/Verify.ps1 -ReleaseTag v1.1.0` on the v1.1.0 checkout. The verifier builds separate deployments, sends the old writer to the new reader and the new writer to the old reader, and checks the binary receipts. Its NuGet feed and cache are temporary. |
| Adopt deliberately | On a consumer branch change the exact pin from `[1.0.0]` to `[1.1.0]`, restore, rebuild and run both apps. The console lists `CustomerReference`; the API can read the value sent by the newer writer. Merge when ready. |

## What travels over HTTP?

`POST /invoices` uses `application/avro-binary` in both directions. Each body is a single-record, uncompressed **Avro Object Container File**. Its magic is `4F 62 6A 01`. The header includes the writer's schema in Avro's standard JSON schema notation. The **record values** inside the data block use Avro binary encoding. The reader uses the writer's schema from the message and its own schema from the installed package to resolve differences.

A self-contained header makes the two versions interoperable without a live schema lookup. It adds overhead for a single small invoice. This example demonstrates typed binary interoperability and schema evolution; measure representative batches before making bandwidth claims. The endpoint rejects JSON with HTTP 415 and malformed containers with HTTP 400. [Apache Avro file format](https://avro.apache.org/docs/1.12.0/specification/#object-container-files) · [GitHub Packages for NuGet](https://docs.github.com/en/packages/working-with-a-github-packages-registry/working-with-the-nuget-registry)
