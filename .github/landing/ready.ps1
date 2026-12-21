param([ValidateSet('Permanent','TestStart','TestCheck','TestCleanup','Wait')][string]$Mode = 'Wait')
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
Set-Location "$PSScriptRoot/../.."
if ((Get-Content landing.env -Raw) -cnotmatch '\ALANDING_PORT=([1-9][0-9]{0,4})\r?\n?\z' -or [int]$Matches[1] -gt 65535) {
    throw 'Invalid landing.env'
}
$port = $Matches[1]
$project = $env:COMPOSE_PROJECT_NAME
if ($null -ne $env:LANDING_PORT -or $null -ne $env:COMPOSE_FILE -or $null -ne $env:COMPOSE_ENV_FILES) {
    throw 'Unexpected Compose override'
}
$compose = @('compose','--env-file','landing.env','-f','compose.yaml')
$test = $Mode -ne 'Permanent'
if ($test) {
    if ($project -cnotmatch '\A(research-ci|research195tests|research207tests|research197-check|pair-[0-9a-f-]{36})\z' -or
        $env:CODEX_SIMULATION -ne '1' -or $env:RESEARCH_PORT -notmatch '\A[1-9][0-9]{0,4}\z' -or
        [int]$env:RESEARCH_PORT -gt 65535 -or $env:RESEARCH_PORT -in @($port,'58195')) {
        throw 'Unsafe test project or port (including the legacy binding)'
    }
    $port = $env:RESEARCH_PORT
} elseif ($project -cne 'research195' -or $env:CODEX_SIMULATION -ne '0' -or $null -ne $env:RESEARCH_PORT) {
    throw 'Expected the permanent project'
}
try {
    if ($test) { $env:LANDING_PORT = $port }
    $model = docker @compose config --format json | ConvertFrom-Json
    $binding = $model.services.web.ports
    if ($model.name -cne $project -or $binding.Count -ne 1 -or $binding[0].host_ip -ne '127.0.0.1' -or
        $binding[0].published -cne $port -or $binding[0].target -ne 8080 -or
        $model.volumes.PSObject.Properties.Name.Count -ne 4 -or @($model.networks.PSObject.Properties).Count -ne 1 -or
        $model.networks.default.name -cne "$($project)_default" -or $model.networks.default.external -or
        $model.services.coordinator.ports -or $model.services.PSObject.Properties.Name.Count -ne 2) {
        throw 'Unexpected Compose topology'
    }
    $paths = @{web=@{'/data'='data';'/archive'='archive'}; coordinator=@{'/data'='coordinator-logs';'/home/app/.codex'='codex'}}
    $volumes = @()
    foreach ($role in $paths.Keys) {
        $service = $model.services.$role
        if ($service.environment.CODEX_SIMULATION -ne $env:CODEX_SIMULATION -or $service.volumes.Count -ne 2 -or
            $service.networks.PSObject.Properties.Name -cnotcontains 'default' -or @($service.networks.PSObject.Properties).Count -ne 1 -or $service.network_mode) { throw 'Unexpected service configuration' }
        foreach ($mount in $service.volumes) {
            $key = $paths[$role][$mount.target]
            $volume = $model.volumes.$key
            if (!$key -or $mount.type -ne 'volume' -or $mount.source -cne $key -or $volume.external -or
                $volume.driver_opts -or $volume.name -cne "$($project)_$key") { throw 'Unexpected volume' }
            $volumes += $volume.name
        }
    }
    if (!$test) { return "http://127.0.0.1:$port" }
    $label = "label=com.docker.compose.project=$project"
    $ids = @(docker ps -aq --filter $label)
    $network = $model.networks.default.name
    if ($Mode -eq 'TestStart') {
        if ($ids.Count -or (docker network ls --format '{{.Name}}') -ccontains $network -or
            (docker volume ls -q | Where-Object { $_ -cin $volumes }) -or (docker ps -q --filter "publish=$port")) {
            throw 'Test resources already in use'
        }
        $probe = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, [int]$port)
        try { $probe.Start() } finally { $probe.Stop() }
        docker @compose up -d --no-build --pull never
        return
    }
    if ($ids.Count -ne 2) { throw 'Expected an isolated pair' }
    $containers = docker inspect @ids | ConvertFrom-Json
    foreach ($role in $paths.Keys) {
        $c = @($containers | Where-Object { $_.Config.Labels.'com.docker.compose.service' -ceq $role })
        if ($c.Count -ne 1) { throw 'Unexpected service identity' }
        $c = $c[0]
        if ($c.Config.Env -cnotcontains 'CODEX_SIMULATION=1' -or $c.Mounts.Count -ne 2 -or
            !$c.NetworkSettings.Networks.$network -or @($c.NetworkSettings.Networks.PSObject.Properties).Count -ne 1) { throw 'Unexpected test container' }
        foreach ($m in $c.Mounts) {
            if ($m.Type -ne 'volume' -or $m.Name -cne "$($project)_$($paths[$role][$m.Destination])") { throw 'Unsafe mount' }
        }
        if ($role -eq 'web') {
            $actual = $c.NetworkSettings.Ports.'8080/tcp'
            if ($actual.Count -ne 1 -or $actual[0].HostIp -ne '127.0.0.1' -or $actual[0].HostPort -cne $port) { throw 'Unexpected test address' }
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
    if ($test) { $env:LANDING_PORT = $null }
}
