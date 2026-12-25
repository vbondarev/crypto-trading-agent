param([string]$Context, [string]$Cache, [string]$FixtureArchive)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
foreach ($forbidden in 'src/Simulator.Migrator/Seed','src/Simulator.Hosting/appsettings.json','bundle.json') {
    if (Test-Path -LiteralPath (Join-Path $Context $forbidden)) { throw 'Unexpected production input in test context' }
}
$elapsed = [Diagnostics.Stopwatch]::StartNew()
$tag = "postgres-tests:$([guid]::NewGuid())"
$options = @()
if ($Cache -ne 'off') { $options += '--cache-from=type=gha,scope=landing-amd64' }
$PSNativeCommandUseErrorActionPreference = $false
$buildLog = docker buildx build --platform linux/amd64 --progress=plain --target postgres-tests --load -t $tag @options -f "$Context/src/Simulator.WebApi/Dockerfile" $Context 2>&1
$PSNativeCommandUseErrorActionPreference = $true
if ($LASTEXITCODE) {
    throw 'PostgreSQL test build failed'
}
$buildLog | Where-Object { "$_" -match '^#\d+ (CACHED|DONE)' } | ForEach-Object { Write-Host "$_" }
Write-Host "PostgreSQL test build: $($elapsed.Elapsed)"
if (!(docker image ls postgres:16-alpine --quiet)) {
    docker pull postgres:16-alpine | ForEach-Object { Write-Host "$_" }
}
$private = [IO.Directory]::CreateTempSubdirectory('db-test-')
$secret = Join-Path $private.FullName 'secret'
[IO.File]::WriteAllText($secret,[Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32)))
if (!$IsWindows) { chmod 444 $secret }
$network = docker network create --internal "pg-$([guid]::NewGuid())"
try {
    $db = docker run -d --network $network --network-alias db --mount "type=bind,src=$secret,dst=/run/test-secret,readonly" `
        -e POSTGRES_PASSWORD_FILE=/run/test-secret -e POSTGRES_USER=research_owner -e POSTGRES_DB=research_test postgres:16-alpine
    try {
        foreach ($attempt in 1..60) {
            $PSNativeCommandUseErrorActionPreference = $false
            docker exec $db pg_isready -h 127.0.0.1 -U research_owner -d research_test -q
            $PSNativeCommandUseErrorActionPreference = $true
            if (!$LASTEXITCODE) { break }
            Start-Sleep -Milliseconds 500
        }
        if ($LASTEXITCODE) { throw 'Test database unavailable' }
        docker exec $db psql -X -U research_owner -d research_test -v ON_ERROR_STOP=1 -c 'CREATE ROLE research_app LOGIN' | ForEach-Object { Write-Host "$_" }
        $results = docker run --rm --network $network --mount "type=bind,src=$secret,dst=/run/test-secret,readonly" $tag sh -ec `
            'export RESEARCH_TEST_DATABASE="Host=db;Database=research_test;Username=research_owner;Password=$(cat /run/test-secret)"; exec dotnet Simulator.Postgres.Tests.dll -failSkips -noColor -noAutoReporters'
        $results | ForEach-Object { Write-Host "$_" }
        # Минимум проверок утверждённого профиля. Пропуски и неполный прогон блокируют поставку.
        if ($LASTEXITCODE -or ($results -join "`n") -notmatch 'Total:\s*(?<total>\d+),\s*Errors:\s*0,\s*Failed:\s*0,\s*Skipped:\s*0,\s*Not Run:\s*0\b' -or
            [int]$Matches.total -lt 31) {
            throw 'Профиль PostgreSQL не подтвердил успешный прогон без пропусков'
        }
    } finally {
        docker rm -fv $db | Out-Null
    }
    if ($FixtureArchive) {
        $export = docker create --network none $tag tar -C /fixture -cf /tmp/fixture.tar .
        try {
            docker start -a $export | Out-Host
            if ((docker inspect -f '{{.State.ExitCode}}' $export) -cne '0') { throw 'Fixture archive creation failed' }
            docker cp "$($export):/tmp/fixture.tar" $FixtureArchive | Out-Host
        } finally {
            docker rm -v $export | Out-Null
        }
    }
} finally {
    docker network rm $network | Out-Null
    # PowerShell требует -Force для удаления временного файла с правами 0444.
    Remove-Item -LiteralPath $secret -Force
    Remove-Item -LiteralPath $private.FullName
    docker image rm $tag | Out-Null
}
Write-Host "PostgreSQL build and tests: $($elapsed.Elapsed)"
[pscustomobject]@{ Role='postgres' }
