param([ValidateSet('Permanent','TestStart','TestCheck','TestCleanup','Wait')][string]$Mode = 'Wait',
    [switch]$CheckMigrationFailure, [switch]$LocalAcceptance,
    [string]$StartAt, [switch]$Recreate,
    [ValidateSet('Pull','Import')][string]$Operation,
    [string]$HistoryFile)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
Set-Location "$PSScriptRoot/../.."
if ((Get-Content landing.env -Raw) -cnotmatch '\ALANDING_PORT=([1-9][0-9]{0,4})\r?\nPOSTGRES_PORT=([1-9][0-9]{0,4})\r?\n?\z' -or
    [int]$Matches[1] -gt 65535 -or [int]$Matches[2] -gt 65535 -or $Matches[1] -eq $Matches[2]) {
    throw 'Invalid landing.env'
}
$port = $Matches[1]
$dbPort = $Matches[2]
$project = $env:COMPOSE_PROJECT_NAME
if ($null -ne $env:POSTGRES_PORT -or $null -ne $env:LANDING_PORT -or $null -ne $env:COMPOSE_FILE -or $null -ne $env:COMPOSE_ENV_FILES) {
    throw 'Unexpected Compose override'
}
$compose = @('compose','--env-file','landing.env','-f','compose.yaml')
$test = $Mode -ne 'Permanent'
$address = "http://127.0.0.1:$port"
if (($Operation -and ($test -or $StartAt)) -or ([bool]$HistoryFile -ne ($Operation -eq 'Import')) -or
    ($StartAt -and ($test -or $StartAt -cne $address)) -or ($Recreate -and !$StartAt)) {
    throw 'Проверьте режим запуска и адрес'
}
if ($LocalAcceptance -and (!$test -or $env:CI -or $env:GITHUB_ACTIONS -or $env:GITHUB_ENV -or
    $env:DOCKER_HOST -or $env:RESEARCH_SEED_DIR -or $project -cnotmatch '\Apair-[0-9a-f-]{36}\z')) {
    throw 'Local acceptance requires a new local project without overrides'
}
if ($test) {
    . "$PSScriptRoot/test-env.ps1" -HelpersOnly
    $root = Split-Path $env:POSTGRES_OWNER_FILE
    Assert-TestEnvironmentDirectory $root
    if ($env:RESEARCH_SEED_DIR) { throw 'Test seed override is forbidden' }
    # Штатный Compose монтирует Seed из корня проекта в /seed.
    $seedRoot = Join-Path $PWD.Path 'src/Simulator.Migrator/Seed'
    if ($LocalAcceptance) {
        $endpoint = docker context inspect --format '{{.Endpoints.docker.Host}}'
        if ($endpoint -cnotin 'npipe:////./pipe/dockerDesktopLinuxEngine','npipe:////./pipe/docker_engine','unix:///var/run/docker.sock') {
            throw 'Local Docker required for acceptance'
        }
        if ($Mode -eq 'TestStart') { $CheckMigrationFailure = $true }
    }
    Assert-InputItem $seedRoot $true
    foreach ($table in $seedTables) { Assert-InputItem "$seedRoot/$table.json" $false }
} elseif ($env:RESEARCH_SEED_DIR -and [IO.Path]::IsPathFullyQualified($env:RESEARCH_SEED_DIR)) {
    $seedRoot = (Get-Item -LiteralPath $env:RESEARCH_SEED_DIR -ErrorAction Stop).FullName
} else { throw 'Set RESEARCH_SEED_DIR to the reviewed directory of JSON files' }
if (!(Test-Path -LiteralPath $seedRoot -PathType Container)) { throw 'Missing seed directory' }
$lease = $null
. "$PSScriptRoot/bootstrap.ps1"
. "$PSScriptRoot/target.ps1"
if ($test) { Test-ResearchTarget }
function Wait-LandingServices {
    foreach ($i in 1..40) {
        try {
            $null = Invoke-RestMethod "http://127.0.0.1:$port/health" -TimeoutSec 2
            $null = docker @compose exec -T coordinator bash -c 'exec 3<>/dev/tcp/localhost/8080; printf "GET /health HTTP/1.0\r\n\r\n" >&3; head -1 <&3 | grep "200"'
            if (!$LASTEXITCODE) { return }
        } catch { }
        Start-Sleep 1
    }
    throw 'Compose readiness timeout'
}
function Initialize-ProjectVolume {
    $volume = "${project}_pgdata"
    $existing = docker volume ls --format '{{.Name}}'
    if ($existing -cnotcontains $volume) {
        docker volume create --label "com.docker.compose.project=$project" --label 'com.docker.compose.volume=pgdata' $volume | Out-Null
    }
    Initialize-ResearchCluster $volume
}
if ($test) {
    if ($project -cnotmatch '\A(research-ci|research195tests|research207tests|research197-check|pair-[0-9a-f-]{36})\z' -or
        $env:CODEX_SIMULATION -ne '1' -or $env:RESEARCH_PORT -notmatch '\A[1-9][0-9]{0,4}\z' -or
        [int]$env:RESEARCH_PORT -gt 65535 -or $env:RESEARCH_PORT -in @($port,$dbPort,'58195') -or
        $env:RESEARCH_DB_PORT -notmatch '\A[1-9][0-9]{0,4}\z' -or [int]$env:RESEARCH_DB_PORT -gt 65535 -or
        $env:RESEARCH_DB_PORT -in @($port,$dbPort,'58195',$env:RESEARCH_PORT)) {
        throw 'Unsafe test project or port (including the legacy binding)'
    }
    $port = $env:RESEARCH_PORT
    $dbPort = $env:RESEARCH_DB_PORT
} elseif ($project -cne 'research195' -or $env:CODEX_SIMULATION -ne '0' -or $null -ne $env:RESEARCH_PORT) {
    throw 'Expected the permanent project'
} else {
    . "$PSScriptRoot/local-secrets.ps1"
    $store = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'CryptoAgent-projections'
    Initialize-LandingSecrets -Project $PWD.Path -Root $store -Lease ([ref]$lease)
}
try {
    if ($test) { $env:LANDING_PORT = $port; $env:POSTGRES_PORT = $dbPort }
    if ($test) {
        $model = docker @compose --profile tools config --format json | ConvertFrom-Json
    } else {
        try {
            $model = docker @compose --profile tools config --format json 2>$null | ConvertFrom-Json
            if ($LASTEXITCODE -or $model.secrets.owner.file -cne $env:POSTGRES_OWNER_FILE -or
                $model.secrets.web.file -cne $env:POSTGRES_WEB_FILE -or $model.secrets.app.file -cne $env:POSTGRES_APP_FILE) { throw 'Подмена источника' }
        } catch { throw 'Ошибка проверки локальной конфигурации Compose [***]' }
    }
    $importer = $model.services.importer
    $images = @($model.services.web.image, $model.services.coordinator.image, $model.services.migrate.image, $importer.image)
    if (($images | Sort-Object -Unique).Count -ne 4 -or $importer.profiles.Count -ne 1 -or
        $importer.profiles[0] -cne 'tools' -or $importer.ports -or $importer.volumes -or
        $importer.secrets.Count -ne 1 -or $importer.secrets[0].source -cne 'app' -or
        @($importer.depends_on.PSObject.Properties).Count -ne 1 -or
        $importer.depends_on.db.condition -cne 'service_healthy') { throw 'Unexpected importer configuration' }
    $init = $model.services.initialize
    $mount = $init.volumes[0]
    if ($init.image -cne $model.services.migrate.image -or $init.ports -or
        ($init.command -join ' ') -cne 'init --directory /seed' -or
        $init.depends_on.migrate.condition -cne 'service_completed_successfully' -or
        $init.volumes.Count -ne 1 -or $mount.type -cne 'bind' -or !$mount.read_only -or
        $mount.target -cne '/seed' -or $mount.bind.create_host_path -or
        [IO.Path]::GetFullPath($mount.source) -cne [IO.Path]::GetFullPath($seedRoot)) {
        throw 'Unexpected initialization settings'
    }
    $binding = $model.services.web.ports
    $pg = $model.services.db.ports
    if ($model.name -cne $project -or $binding.Count -ne 1 -or $binding[0].host_ip -ne '127.0.0.1' -or
        $binding[0].published -cne $port -or $binding[0].target -ne 8080 -or
        $pg.Count -ne 1 -or $pg[0].host_ip -ne '127.0.0.1' -or $pg[0].published -cne $dbPort -or $pg[0].target -ne 5432 -or
        $model.services.web.cap_drop -cnotcontains 'ALL' -or $model.services.web.security_opt -cnotcontains 'no-new-privileges:true' -or
        $model.services.migrate.ports -or $model.services.migrate.image -ceq $model.services.web.image -or
        $model.services.web.depends_on.initialize.condition -ne 'service_completed_successfully' -or
        $model.services.coordinator.depends_on.initialize.condition -ne 'service_completed_successfully' -or
        $model.services.migrate.depends_on.db.condition -ne 'service_healthy' -or
        $model.volumes.PSObject.Properties.Name.Count -ne 5 -or @($model.networks.PSObject.Properties).Count -ne 1 -or
        $model.networks.default.name -cne "$($project)_default" -or $model.networks.default.external -or
        $model.services.coordinator.ports -or $model.services.PSObject.Properties.Name.Count -ne 6) {
        throw 'Unexpected Compose topology'
    }
    $paths = @{
        web=@{'/data'='web-logs';'/archive'='instructions';'/pgspace'='pgdata'}
        coordinator=@{'/data'='service-logs';'/home/app/.codex'='profiles'}
        db=@{'/var/lib/postgresql/data'='pgdata'}
        migrate=@{}
        initialize=@{"/seed"="bind"}
    }
    $secrets = @{web=@('web'); coordinator=@(); db=@(); migrate=@('owner'); initialize=@('owner')}
    $volumes = @()
    foreach ($role in $paths.Keys) {
        $service = $model.services.$role
        $count = $paths[$role].Count
        if (($role -in 'web','coordinator' -and $service.environment.CODEX_SIMULATION -ne $env:CODEX_SIMULATION) -or
            $service.volumes.Count -ne $count -or $service.secrets.Count -ne $secrets[$role].Count -or
            $service.networks.PSObject.Properties.Name -cnotcontains 'default' -or @($service.networks.PSObject.Properties).Count -ne 1 -or $service.network_mode) { throw 'Unexpected service configuration' }
        foreach ($secret in $service.secrets) {
            if ($secret.source -cnotin $secrets[$role] -or ($secret.target -and $secret.target -cnotin @($secret.source,"/run/secrets/$($secret.source)"))) { throw 'Unexpected secret' }
        }
        foreach ($mount in $service.volumes) {
            if ($role -eq 'initialize') { continue }
            if ($mount.target -eq '/pgspace' -and (!$mount.read_only -or $mount.volume.subpath -cne 'space')) { throw 'Unsafe space probe' }
            $key = $paths[$role][$mount.target]
            $volume = $model.volumes.$key
            if (!$key -or $mount.type -ne 'volume' -or $mount.source -cne $key -or $volume.external -or
                $volume.driver_opts -or $volume.name -cne "$($project)_$key") { throw 'Unexpected volume' }
            $volumes += $volume.name
        }
    }
    if (!$test) {
        if ($Operation -eq 'Pull') {
            docker @compose --profile tools pull
            return
        }
        if ($StartAt -or $Operation -eq 'Import') {
            Initialize-ProjectVolume
            docker @compose up -d --no-build --pull never --wait db *> $null
            foreach ($role in 'importer','migrate') {
                docker @compose run --rm -T --no-deps $role --check-role *> $null
                if ($LASTEXITCODE) { throw 'Проверка доступа к БД отклонена' }
            }
            if ($Operation -eq 'Import') {
                docker @compose run --rm --no-deps -T migrate
                docker @compose run --rm --no-deps -T initialize
                Get-Content -Encoding utf8 -LiteralPath $HistoryFile | docker @compose run --rm --no-deps -T importer
                return
            }
            $options = @('up','-d','--no-build','--pull','never','--wait')
            if ($Recreate) { $options += '--force-recreate' }
            try {
                docker @compose @options *> $null
                if ($LASTEXITCODE) { throw 'Compose' }
                Wait-LandingServices
            } catch { throw 'Локальный запуск не завершён. Секреты [***]' }
        }
        return $address
    }
    $label = "label=com.docker.compose.project=$project"
    $ids = @(docker ps -aq --no-trunc --filter $label)
    $network = $model.networks.default.name
    $cleanupMarker = Join-Path $root 'started-project'
    if ($Mode -eq 'TestCleanup') {
        foreach ($role in 'OWNER','APP','WEB') {
            if ((Get-Item "Env:POSTGRES_${role}_FILE" -ErrorAction SilentlyContinue).Value -cne (Join-Path $root $role)) {
                throw 'Unexpected test credential path'
            }
        }
        $existingVolumes = @(docker volume ls -q | Where-Object { $_ -cin $volumes })
        $hasNetwork = (docker network ls --format '{{.Name}}') -ccontains $network
        if ($ids.Count -or $existingVolumes.Count -or $hasNetwork) {
            Assert-InputItem $cleanupMarker $false
            if ([IO.File]::ReadAllText($cleanupMarker) -cne $project) { throw 'Unexpected cleanup project' }
            if ($ids.Count) {
                foreach ($container in (docker inspect @ids | ConvertFrom-Json)) {
                    if ($container.Config.Labels.'com.docker.compose.project' -cne $project -or
                        $container.Config.Labels.'com.docker.compose.service' -cnotin $model.services.PSObject.Properties.Name -or
                        ($container.Mounts | Where-Object { $_.Type -ceq 'volume' -and $_.Name -cnotin $volumes })) {
                        throw 'Unexpected cleanup container'
                    }
                }
            }
            if ($hasNetwork) {
                $matchingNetworks = @(docker network ls --no-trunc --format '{{.ID}} {{.Name}}' |
                    Where-Object { ($_ -split ' ', 2)[1] -ceq $network })
                if ($matchingNetworks.Count -ne 1) { throw 'Ambiguous cleanup network' }
                $networkId = ($matchingNetworks[0] -split ' ', 2)[0]
                $networkInfo = docker network inspect $networkId | ConvertFrom-Json | Select-Object -First 1
                if ($networkInfo.Labels.'com.docker.compose.project' -cne $project -or
                    $networkInfo.Labels.'com.docker.compose.network' -cne 'default' -or
                    ($networkInfo.Containers.PSObject.Properties.Name | Where-Object { $_ -and $_ -cnotin $ids })) {
                    throw 'Unexpected cleanup network'
                }
            }
            foreach ($volumeName in $existingVolumes) {
                $volumeInfo = docker volume inspect $volumeName | ConvertFrom-Json | Select-Object -First 1
                $volumeKey = $volumeName.Substring($project.Length + 1)
                if ($volumeInfo.Labels.'com.docker.compose.project' -cne $project -or
                    $volumeInfo.Labels.'com.docker.compose.volume' -cne $volumeKey -or
                    (docker ps -aq --no-trunc --filter "volume=$volumeName" | Where-Object { $_ -cnotin $ids })) {
                    throw 'Unexpected cleanup volume'
                }
            }
            docker @compose down -v
        }
        if (Test-Path -LiteralPath $cleanupMarker) {
            Assert-InputItem $cleanupMarker $false
            if ([IO.File]::ReadAllText($cleanupMarker) -cne $project) { throw 'Unexpected cleanup project' }
            [IO.File]::Delete($cleanupMarker)
        }
        Remove-TestEnvironmentFiles $root
        $env:POSTGRES_OWNER_FILE = $null
        $env:POSTGRES_APP_FILE = $null
        $env:POSTGRES_WEB_FILE = $null
        $env:RESEARCH_DB_PORT = $null
        return
    }
    if ($Mode -eq 'TestStart') {
        if ($ids.Count -or (docker network ls --format '{{.Name}}') -ccontains $network -or
            (docker volume ls -q | Where-Object { $_ -cin $volumes }) -or (docker ps -q --filter "publish=$port")) {
            throw 'Test resources already in use'
        }
        foreach ($address in $port,$dbPort) {
            $probe = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, [int]$address)
            try { $probe.Start() } finally { $probe.Stop() }
        }
        $null = New-Item -ItemType File -Path $cleanupMarker -Value $project
        Initialize-ProjectVolume
        if ($CheckMigrationFailure) {
            # Имитация неверной настройки только для мигратора в одноразовом проекте.
            $PSNativeCommandUseErrorActionPreference = $false
            $null = '{"services":{"migrate":{"environment":{"Postgres__Port":"invalid"}}}}' |
                docker @compose -f - up -d --no-build --pull never 2>&1
            $failed = $LASTEXITCODE
            $PSNativeCommandUseErrorActionPreference = $true
            $migration = docker ps -aq --filter $label --filter label=com.docker.compose.service=migrate
            if (!$failed -or !$migration -or (docker inspect -f '{{.State.Status}}:{{.State.ExitCode}}' $migration) -ne 'exited:1') {
                throw 'Expected migration failure'
            }
            foreach ($role in 'initialize','web','coordinator') {
                $id = docker ps -aq --filter $label --filter "label=com.docker.compose.service=$role"
                if ($id -and (docker inspect -f '{{.State.Status}}' $id) -ne 'created') { throw 'Startup was not blocked' }
            }
            Write-Host 'Startup blocked after migration failure'
            # Проверяем обе разовые команды до запуска служб. Повтор добавляет версию свечи.
            docker @compose run --rm --no-deps -T migrate
            $history = docker @compose exec -T db psql -XAt -U research_owner -d research -c $migrationQuery
            if ($history -cne $migrationHistory) { throw 'Unexpected migration history' }
            $empty = docker @compose exec -T db psql -XAt -U research_owner -d research -c 'SELECT (SELECT count(*) FROM news_publishers), (SELECT count(*) FROM instruments), (SELECT count(*) FROM news_directory), (SELECT count(*) FROM coins)'
            if ($empty -ne '0|0|0|0') { throw 'Migration seeded application data' }
            docker @compose run --rm --no-deps -T initialize
            Assert-SeedCoins (docker @compose exec -T db psql -XAt -U research_owner -d research -c $coinsQuery) $seedRoot -AllowRevisionCount:(!$LocalAcceptance)
            $probe = '{"symbol":"SOLUSDT","opened":1704056340000,"closed":1704056400000,"available":1704056400001,"open":1,"high":2,"low":1,"close":2,"volume":0,"source":"Bybit linear 1m"}'
            foreach ($expected in 1,2) {
                $probe | docker @compose run --rm --no-deps -T importer
                docker @compose run --rm --no-deps -T migrate
                docker @compose run --rm --no-deps -T initialize
                $counts = docker @compose exec -T db psql -XAt -U research_owner -d research -c "SELECT ($migrationQuery), count(*) FROM candle_versions"
                if ($counts -cne "$migrationHistory|$expected") { throw 'Unexpected history after migration or import' }
                Assert-SeedCoins (docker @compose exec -T db psql -XAt -U research_owner -d research -c $coinsQuery) $seedRoot -AllowRevisionCount:(!$LocalAcceptance)
            }
            if (docker ps -q --filter $label --filter label=com.docker.compose.service=web) { throw 'Unexpected Web startup' }
            if (docker ps -q --filter $label --filter label=com.docker.compose.service=coordinator) { throw 'Unexpected coordinator startup' }
            $PSNativeCommandUseErrorActionPreference = $false
            $errors = $probe | docker @compose run --rm --no-deps -T -e Postgres__Host=127.0.0.1 importer 2>&1
            $exit = $LASTEXITCODE
            $PSNativeCommandUseErrorActionPreference = $true
            if ($exit -ne 1 -or "$errors" -notmatch 'ServiceFailed' -or "$errors" -match 'Password=') {
                throw 'Expected safe importer connection failure'
            }
            Write-Host 'Migration and offline import verified'
        }
        docker @compose up -d --no-build --pull never
        return
    }
    if ($ids.Count -ne 5) { throw 'Expected an isolated stack' }
    $containers = docker inspect @ids | ConvertFrom-Json
    foreach ($role in $paths.Keys) {
        $c = @($containers | Where-Object { $_.Config.Labels.'com.docker.compose.service' -ceq $role })
        if ($c.Count -ne 1) { throw 'Unexpected service identity' }
        $c = $c[0]
        $count = $paths[$role].Count + $secrets[$role].Count
        if (($role -in 'web','coordinator' -and $c.Config.Env -cnotcontains 'CODEX_SIMULATION=1') -or
            $c.Mounts.Count -ne $count -or ($role -in 'migrate','initialize' -and ($c.State.Status -ne 'exited' -or $c.State.ExitCode)) -or
            ($role -notin 'migrate','initialize' -and (!$c.NetworkSettings.Networks.$network -or @($c.NetworkSettings.Networks.PSObject.Properties).Count -ne 1))) {
            throw 'Unexpected test container'
        }
        foreach ($m in $c.Mounts) {
            if ($role -eq 'initialize' -and $m.Type -eq 'bind' -and !$m.RW -and $m.Destination -ceq '/seed') {
                if ($IsLinux -and $m.Source -cne $seedRoot) { throw 'Wrong test seed' }
                continue
            }
            if ($m.Type -eq 'bind' -and !$m.RW -and (
                $m.Destination -cin @($secrets[$role] | ForEach-Object { "/run/secrets/$_" }))) { continue }
            if ($m.Type -ne 'volume' -or $m.Name -cne "$($project)_$($paths[$role][$m.Destination])" -or
                ($m.Destination -ceq '/pgspace' -and $m.RW)) { throw 'Unsafe mount' }
        }
        if ($role -in 'web','db') {
            $target = if ($role -eq 'web') { '8080/tcp' } else { '5432/tcp' }
            $expected = if ($role -eq 'web') { $port } else { $dbPort }
            $actual = $c.NetworkSettings.Ports.$target
            if ($actual.Count -ne 1 -or $actual[0].HostIp -ne '127.0.0.1' -or $actual[0].HostPort -cne $expected) { throw 'Unexpected test address' }
        }
    }
    if ($Mode -eq 'TestCheck') { return }
    Wait-LandingServices
} finally {
    if ($lease) { Close-LandingSecrets $lease }
    if ($test) { $env:LANDING_PORT = $null; $env:POSTGRES_PORT = $null }
}
