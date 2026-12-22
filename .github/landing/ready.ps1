param([ValidateSet('Permanent','TestStart','TestCheck','TestCleanup','Wait')][string]$Mode = 'Wait',
    [switch]$CheckMigrationFailure, [ValidateSet('Use','Stage','Activate','Rollback','CancelStage')][string]$SecretAction = 'Use',
    [string]$StartAt, [switch]$Recreate)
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
if (($StartAt -and ($test -or $SecretAction -ne 'Use' -or $StartAt -cne $address)) -or ($Recreate -and !$StartAt)) {
    throw 'Проверьте режим запуска и адрес'
}
$lease = $null
if ($test) {
    if ($SecretAction -ne 'Use') { throw 'Ротация возможна только при локальном запуске' }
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
    $store = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'CryptoAgent-research195'
    Initialize-LandingSecrets -Project $PWD.Path -Root $store -Action $SecretAction -Lease ([ref]$lease)
    if ($SecretAction -in 'Stage','CancelStage') { return }
}
try {
    if ($test) { $env:LANDING_PORT = $port; $env:POSTGRES_PORT = $dbPort }
    if ($test) {
        $model = docker @compose --profile tools config --format json | ConvertFrom-Json
    } else {
        try {
            $model = docker @compose --profile tools config --format json 2>$null | ConvertFrom-Json
            if ($LASTEXITCODE -or $model.secrets.owner.file -cne $env:POSTGRES_OWNER_FILE -or
                $model.secrets.app.file -cne $env:POSTGRES_APP_FILE) { throw 'Подмена источника' }
        } catch { throw 'Ошибка проверки локальной конфигурации Compose [***]' }
    }
    $importer = $model.services.importer
    $images = @($model.services.web.image, $model.services.coordinator.image, $model.services.migrate.image, $importer.image)
    if (($images | Sort-Object -Unique).Count -ne 4 -or $importer.profiles.Count -ne 1 -or
        $importer.profiles[0] -cne 'tools' -or $importer.ports -or $importer.volumes -or
        $importer.secrets.Count -ne 1 -or $importer.secrets[0].source -cne 'app' -or
        @($importer.depends_on.PSObject.Properties).Count -ne 1 -or
        $importer.depends_on.db.condition -cne 'service_healthy') { throw 'Unexpected importer configuration' }
    $binding = $model.services.web.ports
    $pg = $model.services.db.ports
    if ($model.name -cne $project -or $binding.Count -ne 1 -or $binding[0].host_ip -ne '127.0.0.1' -or
        $binding[0].published -cne $port -or $binding[0].target -ne 8080 -or
        $pg.Count -ne 1 -or $pg[0].host_ip -ne '127.0.0.1' -or $pg[0].published -cne $dbPort -or $pg[0].target -ne 5432 -or
        $model.services.web.cap_drop -cnotcontains 'ALL' -or $model.services.web.security_opt -cnotcontains 'no-new-privileges:true' -or
        $model.services.migrate.ports -or $model.services.migrate.image -ceq $model.services.web.image -or
        $model.services.web.depends_on.migrate.condition -ne 'service_completed_successfully' -or
        $model.services.coordinator.depends_on.migrate.condition -ne 'service_completed_successfully' -or
        $model.services.migrate.depends_on.db.condition -ne 'service_healthy' -or
        $model.volumes.PSObject.Properties.Name.Count -ne 5 -or @($model.networks.PSObject.Properties).Count -ne 1 -or
        $model.networks.default.name -cne "$($project)_default" -or $model.networks.default.external -or
        $model.services.coordinator.ports -or $model.services.PSObject.Properties.Name.Count -ne 5) {
        throw 'Unexpected Compose topology'
    }
    $paths = @{
        web=@{'/data'='web-logs';'/archive'='instructions';'/pgspace'='pgdata'}
        coordinator=@{'/data'='service-logs';'/home/app/.codex'='profiles'}
        db=@{'/var/lib/postgresql/data'='pgdata'}
        migrate=@{}
    }
    $init = '/docker-entrypoint-initdb.d/10-roles.sh'
    $secrets = @{web=@('app'); coordinator=@(); db=@('owner','app'); migrate=@('owner')}
    $volumes = @()
    foreach ($role in $paths.Keys) {
        $service = $model.services.$role
        $count = $paths[$role].Count + [int]($role -eq 'db')
        if (($role -in 'web','coordinator' -and $service.environment.CODEX_SIMULATION -ne $env:CODEX_SIMULATION) -or
            $service.volumes.Count -ne $count -or $service.secrets.Count -ne $secrets[$role].Count -or
            $service.networks.PSObject.Properties.Name -cnotcontains 'default' -or @($service.networks.PSObject.Properties).Count -ne 1 -or $service.network_mode) { throw 'Unexpected service configuration' }
        foreach ($secret in $service.secrets) {
            if ($secret.source -cnotin $secrets[$role] -or ($secret.target -and $secret.target -cnotin @($secret.source,"/run/secrets/$($secret.source)"))) { throw 'Unexpected secret' }
        }
        foreach ($mount in $service.volumes) {
            if ($role -eq 'db' -and $mount.target -ceq $init -and $mount.type -eq 'bind' -and $mount.read_only -and
                [IO.Path]::GetFullPath($mount.source) -eq (Resolve-Path docker/init.sh).Path) { continue }
            if ($mount.target -eq '/pgspace' -and (!$mount.read_only -or $mount.volume.subpath -cne 'space')) { throw 'Unsafe space probe' }
            $key = $paths[$role][$mount.target]
            $volume = $model.volumes.$key
            if (!$key -or $mount.type -ne 'volume' -or $mount.source -cne $key -or $volume.external -or
                $volume.driver_opts -or $volume.name -cne "$($project)_$key") { throw 'Unexpected volume' }
            $volumes += $volume.name
        }
    }
    if (!$test) {
        if ($StartAt) {
            $options = @('up','-d','--no-build','--pull','never','--wait')
            if ($Recreate) { $options += '--force-recreate' }
            try {
                docker @compose @options *> $null
                if ($LASTEXITCODE) { throw 'Compose' }
            } catch { throw 'Локальный запуск не завершён. Секреты [***]' }
        }
        return $address
    }
    $label = "label=com.docker.compose.project=$project"
    $ids = @(docker ps -aq --filter $label)
    $network = $model.networks.default.name
    if ($Mode -eq 'TestStart') {
        if ($ids.Count -or (docker network ls --format '{{.Name}}') -ccontains $network -or
            (docker volume ls -q | Where-Object { $_ -cin $volumes }) -or (docker ps -q --filter "publish=$port")) {
            throw 'Test resources already in use'
        }
        foreach ($address in $port,$dbPort) {
            $probe = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, [int]$address)
            try { $probe.Start() } finally { $probe.Stop() }
        }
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
            foreach ($role in 'web','coordinator') {
                $id = docker ps -aq --filter $label --filter "label=com.docker.compose.service=$role"
                if ($id -and (docker inspect -f '{{.State.Status}}' $id) -ne 'created') { throw 'Startup was not blocked' }
            }
            Write-Host 'Startup blocked after migration failure'
            # Проверяем обе разовые команды до запуска служб. Повтор добавляет версию свечи.
            docker @compose run --rm --no-deps -T migrate
            $probe = '{"symbol":"SOLUSDT","opened":1704056340000,"closed":1704056400000,"available":1704056400001,"open":1,"high":2,"low":1,"close":2,"volume":0,"source":"Bybit linear 1m"}'
            foreach ($expected in 1,2) {
                $probe | docker @compose run --rm --no-deps -T importer
                docker @compose run --rm --no-deps -T migrate
                $counts = docker @compose exec -T db psql -XAt -U research_owner -d research -c 'SELECT (SELECT count(*) FROM "__EFMigrationsHistory"), count(*) FROM candle_versions'
                if ($counts -ne "2|$expected") { throw 'Unexpected history after migration or import' }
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
    if ($ids.Count -ne 4) { throw 'Expected an isolated stack' }
    $containers = docker inspect @ids | ConvertFrom-Json
    foreach ($role in $paths.Keys) {
        $c = @($containers | Where-Object { $_.Config.Labels.'com.docker.compose.service' -ceq $role })
        if ($c.Count -ne 1) { throw 'Unexpected service identity' }
        $c = $c[0]
        $count = $paths[$role].Count + [int]($role -eq 'db') + $secrets[$role].Count
        if (($role -in 'web','coordinator' -and $c.Config.Env -cnotcontains 'CODEX_SIMULATION=1') -or
            $c.Mounts.Count -ne $count -or ($role -eq 'migrate' -and ($c.State.Status -ne 'exited' -or $c.State.ExitCode)) -or
            ($role -ne 'migrate' -and (!$c.NetworkSettings.Networks.$network -or @($c.NetworkSettings.Networks.PSObject.Properties).Count -ne 1))) {
            throw 'Unexpected test container'
        }
        foreach ($m in $c.Mounts) {
            if ($m.Type -eq 'bind' -and !$m.RW -and (($role -eq 'db' -and $m.Destination -ceq $init) -or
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
    if ($Mode -eq 'TestCleanup') {
        docker @compose down -v
        return
    }
    if ($Mode -eq 'TestCheck') { return }
    foreach ($i in 1..40) {
        try {
            $null = Invoke-RestMethod "http://127.0.0.1:$port/health" -TimeoutSec 2
            docker @compose exec -T coordinator bash -c 'exec 3<>/dev/tcp/localhost/8080; printf "GET /health HTTP/1.0\r\n\r\n" >&3; head -1 <&3 | grep "200"'
            if (!$LASTEXITCODE) { return }
        } catch { }
        Start-Sleep 1
    }
    throw 'Compose readiness timeout'
} finally {
    if ($lease) { $lease.Dispose() }
    if ($test) { $env:LANDING_PORT = $null; $env:POSTGRES_PORT = $null }
}
