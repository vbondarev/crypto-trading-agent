param([ValidateSet('read','write','off')][string]$Cache = 'off', [switch]$ExportFixtures)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$dir = Join-Path ([IO.Path]::GetTempPath()) "landing-$([guid]::NewGuid())"
$ctx = Join-Path $dir 'context'
$pair = Join-Path $dir 'pair'
New-Item $pair -ItemType Directory -Force | Out-Null
$testContext = Join-Path $dir 'postgres-context'
& "$PSScriptRoot/prep.ps1" $testContext -PostgresTests
$fixtureArchive = if ($ExportFixtures) { Join-Path $pair 'fixture.tar' }

& "$PSScriptRoot/prep.ps1" $ctx
$script = "$PSScriptRoot/image.ps1"
$postgres = "$PSScriptRoot/postgres.ps1"
$images = @('landing','coordinator','migrator','importer','postgres' | ForEach-Object -Parallel {
    $ErrorActionPreference = 'Stop'
    if ($_ -eq 'postgres') {
        & $using:postgres $using:testContext $using:Cache $using:fixtureArchive
        return
    }
    & $using:script $using:Cache $using:ctx $_ (Join-Path $using:pair "$_.tar")
})
if ($images.Count -ne 5 -or @($images | Where-Object Role -eq 'postgres').Count -ne 1) { throw 'Missing database tests' }
$images = @($images | Where-Object Role -ne 'postgres')
if ($images.Count -ne 4) { throw 'Incomplete set' }
if ($ExportFixtures) {
    $hash = (Get-FileHash -LiteralPath $fixtureArchive).Hash.ToLowerInvariant()
    Write-Host "Landing EF Core $fixtureArchive SHA256 $hash"
    if ($env:GITHUB_OUTPUT) { "fixture_hash=$hash" >> $env:GITHUB_OUTPUT }
}
foreach ($item in $images) {
    $item | Format-List | Out-Host
    if ($env:GITHUB_OUTPUT) {
        $prefix = if ($item.Role -eq 'landing') { '' } elseif ($item.Role -eq 'coordinator') { 'codex_' } else { "$($item.Role)_" }
        "${prefix}hash=$($item.Hash)","${prefix}digest=$($item.Digest)","${prefix}image=$($item.Image)" >> $env:GITHUB_OUTPUT
    }
}
$env:WEB_IMAGE = "pair-web:$([guid]::NewGuid())"
docker tag ($images | Where-Object Role -eq 'landing').Image $env:WEB_IMAGE
$env:COORDINATOR_IMAGE = "pair-codex:$([guid]::NewGuid())"
docker tag ($images | Where-Object Role -eq 'coordinator').Image $env:COORDINATOR_IMAGE
$env:MIGRATOR_IMAGE = "pair-migrator:$([guid]::NewGuid())"
docker tag ($images | Where-Object Role -eq 'migrator').Image $env:MIGRATOR_IMAGE
$env:IMPORTER_IMAGE = "pair-importer:$([guid]::NewGuid())"
docker tag ($images | Where-Object Role -eq 'importer').Image $env:IMPORTER_IMAGE
$env:COMPOSE_PROJECT_NAME = "pair-$([guid]::NewGuid())"
$env:CODEX_SIMULATION = '1'
if ($null -eq $env:RESEARCH_PORT) {
    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    try {
        $listener.Start()
        $env:RESEARCH_PORT = $listener.LocalEndpoint.Port
    } finally { $listener.Stop() }
}
& "$PSScriptRoot/test-env.ps1"
try {
    & "$PSScriptRoot/ready.ps1" -Mode TestStart -CheckMigrationFailure
    & "$PSScriptRoot/ready.ps1"
    & "$PSScriptRoot/smoke.ps1"
} finally {
    & "$PSScriptRoot/ready.ps1" -Mode TestCleanup
}
if ($env:GITHUB_OUTPUT) { "archive=$pair" >> $env:GITHUB_OUTPUT }
