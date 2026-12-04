#requires -Version 7.4
[CmdletBinding()]
param(
    [string] $ReleaseTag,
    [string] $OutputDirectory = (Join-Path $PSScriptRoot '../artifacts')
)

$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$temp = [IO.Directory]::CreateTempSubdirectory('safetynational-pathfinders-avro-contracts-')
$output = [IO.Path]::GetFullPath($OutputDirectory)
$oldPackageCache = $env:NUGET_PACKAGES

# Native processes return exit codes. The same failure must stop both a local rehearsal and a CI run.
function Invoke-Checked([string] $Program, [string[]] $Arguments) {
    & $Program @Arguments | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "$Program exited with code $LASTEXITCODE." }
}

function Pack-Contracts([string] $tree, [string] $number, [string] $baselinePackage) {
    $project = Join-Path $tree 'src/SafetyNational.Pathfinders.Avro.Contracts/SafetyNational.Pathfinders.Avro.Contracts.csproj'
    $arguments = @('pack', $project, '-c', 'Release', '-o', $feed,
        "-p:PackageVersion=$number", "-p:RestoreConfigFile=$config")
    if ($baselinePackage) {
        # The SDK compares the assemblies inside both nupkgs. An Avro-compatible field removal can still break C#.
        $arguments += '-p:EnablePackageValidation=true', "-p:PackageValidationBaselinePath=$baselinePackage"
    }
    Invoke-Checked dotnet $arguments
}

# Export a tagged source tree without switching branches or modifying the developer's working files.
function Export-Tag([string] $tag) {
    $destination = Join-Path $temp.FullName $tag
    if (!(Test-Path -LiteralPath $destination)) {
        $null = New-Item -ItemType Directory -Path $destination
        $archive = Join-Path $temp.FullName "$tag.tar"
        Invoke-Checked git @('archive', '--format=tar', '-o', $archive, $tag)
        Invoke-Checked tar @('-xf', $archive, '-C', $destination)
    }
    return $destination
}

function Publish-Samples([string] $tree, [string] $version, [string] $label) {
    $sampleRoot = Join-Path $tree 'samples'
    $pinFile = Join-Path $sampleRoot 'Directory.Packages.props'
    [xml] $pins = Get-Content -Raw -LiteralPath $pinFile
    $reference = $pins.SelectSingleNode("//PackageVersion[@Include='SafetyNational.Pathfinders.Avro.Contracts']")
    $reference.SetAttribute('Version', "[$version]")
    $pins.Save($pinFile)

    foreach ($app in 'Api', 'Console') {
        $project = Join-Path $sampleRoot "$app/SafetyNational.Pathfinders.Avro.$app.csproj"
        $destination = Join-Path $temp.FullName "$label/$app"
        Invoke-Checked dotnet @('publish', $project, '-c', 'Release', '-o', $destination, '-p:UsePublishedContracts=true', "-p:RestoreConfigFile=$config")
        # Read the runtime manifest emitted by the build, independently of the version requested in XML.
        $manifest = Get-Content -Raw (Join-Path $destination "SafetyNational.Pathfinders.Avro.$app.deps.json") | ConvertFrom-Json
        if (!$manifest.libraries.PSObject.Properties["SafetyNational.Pathfinders.Avro.Contracts/$version"]) {
            throw "$app did not resolve SafetyNational.Pathfinders.Avro.Contracts $version."
        }
    }
}

function Test-Exchange([string] $server, [string] $client) {
    Write-Host "Running binary HTTP exchange: $client console -> $server API."
    $stdout = Join-Path $temp.FullName "$server-$client.log"
    $stderr = Join-Path $temp.FullName "$server-$client.err"
    $options = @{
        FilePath = 'dotnet'; ArgumentList = 'SafetyNational.Pathfinders.Avro.Api.dll', '--urls', 'http://127.0.0.1:0'
        WorkingDirectory = (Join-Path $temp.FullName "$server/Api")
        PassThru = $true; RedirectStandardOutput = $stdout; RedirectStandardError = $stderr
    }
    if ($IsWindows) { $options.WindowStyle = 'Hidden' }
    $process = Start-Process @options
    try {
        # Kestrel allocates its own port. Wait for its listening message instead of racing for a free port.
        $deadline = [DateTime]::UtcNow.AddSeconds(30)
        do {
            Start-Sleep -Milliseconds 150
            $log = [string](Get-Content -LiteralPath $stdout -Raw)
            $address = [regex]::Match($log, 'Now listening on: (http://127\.0\.0\.1:\d+)')
        } until ($address.Success -or $process.HasExited -or [DateTime]::UtcNow -ge $deadline)
        if (!$address.Success) { throw "API startup failed. $log $(Get-Content -LiteralPath $stderr -Raw)" }
        $url = $address.Groups[1].Value

        $console = Join-Path $temp.FullName "$client/Console/SafetyNational.Pathfinders.Avro.Console.dll"
        $transcript = @(& dotnet $console $url)
        $exitCode = $LASTEXITCODE
        $transcript | Out-Host
        if ($exitCode -ne 0) { throw "Binary exchange failed with exit code $exitCode." }
        # These values are reported by each running process. The expected reader state comes
        # from the appropriate source schema, independently of the adapter being tested.
        $expected = if (!$hasReference[$server]) { 'absent' }
            elseif (!$hasReference[$client]) { 'default-null' }
            else { 'present' }
        foreach ($line in @("Client contract: $($appVersion[$client])", "Server contract: $($appVersion[$server])",
            "Server reader CustomerReference: $expected", 'Binary round trip verified.')) {
            if ($transcript -cnotcontains $line) { throw "Missing expected observation: $line" }
        }
        $json = Invoke-WebRequest -Method Post -Uri "$url/invoices" -ContentType 'application/json' -Body '{}' -SkipHttpErrorCheck
        if ($json.StatusCode -ne 415) { throw "Expected HTTP 415 for JSON but received $($json.StatusCode)." }
        $invalid = Invoke-WebRequest -Method Post -Uri "$url/invoices" -ContentType 'application/avro-binary' -Body ([byte[]](1,2,3)) -SkipHttpErrorCheck
        if ($invalid.StatusCode -ne 400) { throw "Expected HTTP 400 for invalid Avro but received $($invalid.StatusCode)." }
    } finally {
        if (!$process.HasExited) { $process.Kill($true); $process.WaitForExit() }
        $process.Dispose()
    }
}

Push-Location $root
try {
    $stableTag = '^v(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$'
    if ($ReleaseTag -and $ReleaseTag -cnotmatch $stableTag) {
        throw 'A stable release tag must have the form vMAJOR.MINOR.PATCH.'
    }
    [xml] $samplePins = Get-Content -Raw (Join-Path $root 'samples/Directory.Packages.props')
    $pinned = $samplePins.SelectSingleNode("//PackageVersion[@Include='SafetyNational.Pathfinders.Avro.Contracts']").GetAttribute('Version')
    if ($pinned -cnotmatch '^\[(\d+\.\d+\.\d+)\]$') { throw "Expected an exact, stable sample pin; found $pinned." }
    $pinned = $Matches[1]

    $tags = @()
    $headCommit = git rev-parse --verify -q HEAD
    if ($headCommit) {
        $mergedTags = @(git tag --merged HEAD)
        if ($LASTEXITCODE -ne 0) { throw 'Read the release tags from a full Git checkout.' }
        foreach ($tag in $mergedTags | Where-Object { $_ -cmatch $stableTag }) {
            $projectAtTag = git ls-tree --name-only $tag -- 'src/SafetyNational.Pathfinders.Avro.Contracts/SafetyNational.Pathfinders.Avro.Contracts.csproj'
            if ($LASTEXITCODE -ne 0) { throw "Could not inspect release tag $tag." }
            if ($projectAtTag) { $tags += $tag }
            else { Write-Host "Ignoring pre-migration tag $tag (different package and Avro names)." }
        }
    }
    $versions = @($tags | ForEach-Object { [version]($_.Substring(1)) } | Sort-Object -Descending)

    # Before the first release, build the exact version needed by the samples.
    $candidate = if ($ReleaseTag) { $ReleaseTag.Substring(1) }
        elseif ($versions.Count) { '{0}.{1}.{2}-ci' -f $versions[0].Major, $versions[0].Minor, ($versions[0].Build + 1) }
        else { $pinned }
    $baseline = if ($ReleaseTag) {
        $number = [version]$candidate
        $versions | Where-Object { $_.Major -eq $number.Major -and $_ -lt $number } | Select-Object -First 1
    } else { $versions | Select-Object -First 1 }

    # One private feed and cache for the entire run. Even an already installed SafetyNational.Pathfinders.Avro.Contracts cannot mask a bad package.
    $feed = (New-Item -ItemType Directory -Path (Join-Path $temp.FullName 'feed')).FullName
    $env:NUGET_PACKAGES = Join-Path $temp.FullName 'packages'
    $config = Join-Path $temp.FullName 'NuGet.config'
    $escapedFeed = [Security.SecurityElement]::Escape($feed)
    @"
<configuration>
  <packageSources><clear/><add key="build" value="$escapedFeed"/><add key="nuget.org" value="https://api.nuget.org/v3/index.json"/></packageSources>
  <packageSourceMapping>
    <packageSource key="build"><package pattern="SafetyNational.Pathfinders.Avro.Contracts"/></packageSource>
    <packageSource key="nuget.org"><package pattern="*"/></packageSource>
  </packageSourceMapping>
</configuration>
"@ | Set-Content -Encoding utf8 $config

    # Copy the checkout (including local edits); builds and test pins only change files in this temporary tree.
    $tree = Join-Path $temp.FullName 'candidate'
    $files = @(git -c core.quotepath=false ls-files --cached --others --exclude-standard)
    if ($LASTEXITCODE -ne 0) { throw 'Could not list source files.' }
    foreach ($file in $files) {
        if (!(Test-Path -LiteralPath $file -PathType Leaf)) { continue }
        $target = Join-Path $tree $file
        $null = [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
        Copy-Item -LiteralPath $file -Destination $target
    }

    $schemaArgs = @('run', '--project', (Join-Path $tree 'tools/SafetyNational.Pathfinders.Avro.ContractCompiler'), '-c', 'Release',
        "-p:RestoreConfigFile=$config", '--', 'validate', (Join-Path $tree 'schemas'))
    $baselinePackage = $null
    if ($baseline) {
        $previous = Export-Tag "v$baseline"
        $schemaArgs += (Join-Path $previous 'schemas')
    }

    # Identify the writer and reader before validation, so an error in the log has a release to compare with.
    $comparison = if ($baseline) { "SafetyNational.Pathfinders.Avro.Contracts $candidate against v$baseline" } else { "SafetyNational.Pathfinders.Avro.Contracts $candidate (first release on this major line)" }
    Write-Host "Validating Avro schemas for $comparison."
    $diagnosticFile = Join-Path $temp.FullName 'schema-validation.stderr'
    & dotnet @schemaArgs 2> $diagnosticFile
    $validationExitCode = $LASTEXITCODE
    $diagnostic = (Get-Content -LiteralPath $diagnosticFile -Raw)?.Trim()
    if ($validationExitCode -ne 0) {
        if (!$diagnostic) { $diagnostic = "See the compiler output above (exit code $validationExitCode)." }
        $message = "Schema validation failed for $comparison. $diagnostic"
        if ($env:GITHUB_ACTIONS -eq 'true') {
            # Escape diagnostic text for GitHub's workflow-command format, including multiline parser errors.
            $annotation = $message.Replace('%', '%25').Replace("`r", '%0D').Replace("`n", '%0A')
            Write-Host "::error title=Avro schema validation failed::$annotation"
        }
        throw $message
    }
    if ($diagnostic) { Write-Host $diagnostic }

    if ($baseline) {
        Pack-Contracts $previous "$baseline" $null
        $baselinePackage = Join-Path $feed "SafetyNational.Pathfinders.Avro.Contracts.$baseline.nupkg"
    }
    Pack-Contracts $tree $candidate $baselinePackage

    if (!(Test-Path -LiteralPath (Join-Path $feed "SafetyNational.Pathfinders.Avro.Contracts.$pinned.nupkg"))) {
        if ($tags -cnotcontains "v$pinned") { throw "Missing tag v$pinned for the pinned sample." }
        Pack-Contracts (Export-Tag "v$pinned") $pinned $null
    }
    $appVersion = @{ pinned = $pinned; 'candidate-build' = $candidate }
    $pinnedTree = if ($pinned -eq $candidate) { $tree } else { Export-Tag "v$pinned" }
    $pinnedInvoice = Get-Content -Raw (Join-Path $pinnedTree 'schemas/InvoiceCreated.avsc') | ConvertFrom-Json
    $candidateInvoice = Get-Content -Raw (Join-Path $tree 'schemas/InvoiceCreated.avsc') | ConvertFrom-Json
    $hasReference = @{
        pinned = $pinnedInvoice.fields.name -ccontains 'CustomerReference'
        'candidate-build' = $candidateInvoice.fields.name -ccontains 'CustomerReference'
    }
    Publish-Samples $tree $pinned 'pinned'
    Test-Exchange 'pinned' 'pinned'
    if ($candidate -ne $pinned) {
        Publish-Samples $tree $candidate 'candidate-build'
        Test-Exchange 'candidate-build' 'pinned'
        Test-Exchange 'pinned' 'candidate-build'
        Test-Exchange 'candidate-build' 'candidate-build'
    }

    $null = [IO.Directory]::CreateDirectory($output)
    Copy-Item -LiteralPath (Join-Path $feed "SafetyNational.Pathfinders.Avro.Contracts.$candidate.nupkg") -Destination $output
    Write-Host "Verified SafetyNational.Pathfinders.Avro.Contracts $candidate. Consumer pin: $pinned. Package directory: $output"
} finally {
    Pop-Location
    $env:NUGET_PACKAGES = $oldPackageCache
    # Never remove a caller-supplied path. This exact directory was allocated by CreateTempSubdirectory above.
    $temp.Delete($true)
}
