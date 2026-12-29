param([switch]$Export, [switch]$HelpersOnly)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
# Используется только при проверке. Нет пути к данным Migrator или настройкам пользователя.
$seedTables = 'coins','instruments','news_publishers','news_channels','project_sources','news_directory'
$migrationHistory = '20261225190000_Init,20261229191721_StrategyRegistry'
$migrationQuery = 'SELECT string_agg("MigrationId",'','' ORDER BY "MigrationId") FROM "__EFMigrationsHistory"'

$coinsQuery = @'
SELECT jsonb_agg((to_jsonb(c)-'instrument_id') || jsonb_build_object('instrument',
    CASE WHEN i.id IS NOT NULL THEN jsonb_build_object('exchange',i.exchange,'market',i.market,'symbol',i.symbol) END)
    ORDER BY c.id)
FROM coins c LEFT JOIN instruments i ON i.id=c.instrument_id
'@

# В исходном каталоге порядок строк произвольный. Сверяем каждую запись по id.
function Assert-SeedCoins([string]$Json, [string]$Seed, [switch]$AllowRevisionCount) {
    $file = Join-Path $Seed 'coins.json'
    Assert-InputItem $file $false
    $expected = [Text.Json.Nodes.JsonNode]::Parse([IO.File]::ReadAllText($file))['rows']
    $actual = [Text.Json.Nodes.JsonNode]::Parse($Json)
    $count = $expected.AsArray().Count
    if (!$count -or (!$AllowRevisionCount -and $count -ne 100) -or $actual.AsArray().Count -ne $count) {
        throw 'Unexpected coin count'
    }
    $byId = @{}
    foreach ($row in $expected.AsArray()) { $byId.Add($row['id'].ToString(), $row) }
    foreach ($coin in $actual.AsArray()) {
        $id = $coin['id'].ToString()
        if (![Text.Json.Nodes.JsonNode]::DeepEquals($byId[$id], $coin)) {
            throw 'Unexpected coin ID, network or instrument binding'
        }
        $byId.Remove($id)
    }
}

function Assert-InputItem([string]$Path, [bool]$Directory) {
    $item = Get-Item -LiteralPath $Path -Force -ErrorAction Stop
    if ($item.PSIsContainer -ne $Directory) { throw 'Unexpected fixture entry' }
    for (; $item; $item = $item.PSIsContainer ? $item.Parent : $item.Directory) {
        if ($item.LinkType -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'Linked fixture input'
        }
    }
}

function Assert-TestEnvironmentDirectory([string]$Root) {
    if ((Split-Path $Root -Leaf) -cnotlike 'landing-test-?*' -or
        (Split-Path $Root) -cne [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath())) {
        throw 'Unexpected test project root'
    }
    Assert-InputItem $Root $true
}

function Remove-TestEnvironmentFiles([string]$Root) {
    Assert-TestEnvironmentDirectory $Root
    $files = foreach ($role in 'OWNER','APP','WEB') {
        $file = Join-Path $Root $role
        if (Test-Path -LiteralPath $file) {
            Assert-InputItem $file $false
            $file
        }
    }
    foreach ($file in $files) { [IO.File]::Delete($file) }
    [IO.Directory]::Delete($Root)
}

function New-SyntheticFixture([string]$Root, [string]$Dll = "$PSScriptRoot/../../tests/Simulator.Core.Tests/bin/Release/postgres/net11.0/Simulator.Postgres.Tests.dll") {
    Assert-InputItem $dll $false
    dotnet $dll --synthetic-fixture $Root | Out-Host
    if ($LASTEXITCODE) { throw 'Synthetic fixture export failed' }
    foreach ($name in $seedTables) { Assert-InputItem "$Root/Seed/$name.json" $false }
}

if ($HelpersOnly) { return }

if ($env:CODEX_SIMULATION -ne '1' -or $env:POSTGRES_OWNER_FILE -or $env:POSTGRES_APP_FILE -or
    $env:POSTGRES_WEB_FILE -or $env:POSTGRES_PORT -or $env:RESEARCH_SEED_DIR) {
    throw 'Expected isolated test environment'
}
if ($Export -and !$env:GITHUB_ENV) { throw 'Expected GITHUB_ENV for export' }
if (!(docker image ls postgres:16-alpine --quiet)) {
    docker pull postgres:16-alpine | Out-Host
}
do {
    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    try {
        $listener.Start()
        $testDbPort = $listener.LocalEndpoint.Port
    } finally { $listener.Stop() }
} while ($testDbPort -in @($env:RESEARCH_PORT,'5432','58195') -or (Get-Content landing.env) -match "=$testDbPort$")

$dir = [IO.Directory]::CreateTempSubdirectory('landing-test-')
$testFiles = [ordered]@{}
try {
    $app = @{ Username='research_app'; Password=[Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32)) }
    $owner = @{ Username='research_owner'; Password=[Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32)) }
    foreach ($role in 'OWNER','APP','WEB') {
        $file = Join-Path $dir.FullName $role
        $projection = if ($role -eq 'OWNER') { $owner } else { $app }
        [IO.File]::WriteAllText($file,($projection | ConvertTo-Json -Compress))
        if (!$IsWindows) { chmod 444 $file }
        $testFiles["POSTGRES_${role}_FILE"] = $file
    }
    if ($Export) {
        $entries = foreach ($name in $testFiles.Keys) { "$name=$($testFiles[$name])" }
        Add-Content -LiteralPath $env:GITHUB_ENV -Value ($entries + "RESEARCH_DB_PORT=$testDbPort") -Encoding utf8
    }
    foreach ($name in $testFiles.Keys) { Set-Item "Env:$name" $testFiles[$name] }
    $env:RESEARCH_DB_PORT = $testDbPort
} catch {
    foreach ($name in $testFiles.Keys) {
        if ((Get-Item "Env:$name" -ErrorAction SilentlyContinue).Value -ceq $testFiles[$name]) {
            Set-Item "Env:$name" $null
        }
    }
    Remove-TestEnvironmentFiles $dir.FullName
    throw
}
