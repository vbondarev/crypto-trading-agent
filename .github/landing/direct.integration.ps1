param([Parameter(Mandatory)][string]$Build, [string]$SeedDirectory)
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$true
. "$PSScriptRoot/policy.ps1"
[array]::Reverse($seedFiles)
$env:CODEX_SIMULATION='1'
. "$PSScriptRoot/local-secrets.ps1"
. "$PSScriptRoot/bootstrap.ps1"
. "$PSScriptRoot/test-env.ps1"
$volume="pair-$([guid]::NewGuid())_pgdata"
$container="test-$volume"
$base=[IO.Directory]::CreateTempSubdirectory('direct231-').FullName
$project=Join-Path $base 'project'
$hosting=Join-Path $project 'src/Simulator.Hosting'
[void][IO.Directory]::CreateDirectory((Split-Path $hosting))
$sid=[Security.Principal.WindowsIdentity]::GetCurrent().User
New-ProtectedDirectory $hosting $sid
$source=Join-Path $hosting 'appsettings.secrets.json'
$services=@()
try {
    [IO.File]::WriteAllText($source,(@{Application=$app;Migrations=$owner;Bls='synthetic-bls';Fred='synthetic-fred'} | ConvertTo-Json))
    docker volume create $volume | Out-Null
    Initialize-ResearchCluster $volume
    docker run --rm -d --name $container -p "127.0.0.1:$($env:RESEARCH_DB_PORT):5432" --mount "type=volume,src=$volume,dst=/var/lib/postgresql/data" -e PGDATA=/var/lib/postgresql/data/cluster --entrypoint gosu postgres:16-alpine postgres postgres | Out-Null
    docker exec $container sh -ec 'for i in 1 2 3 4 5; do if pg_isready -U research_owner -d research; then exit 0; fi; sleep 1; done; exit 1'
    $env:POSTGRES_OWNER_FILE=$env:POSTGRES_APP_FILE=$env:POSTGRES_WEB_FILE=$null
    $ports=@()
    foreach($n in 1,2) {
        $listener=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
        $listener.Start()
        $ports+=$listener.LocalEndpoint.Port
        $listener.Stop()
    }
    $sample=Join-Path $base 'import.ndjson'
    [IO.File]::WriteAllText($sample,'{"symbol":"SOLUSDT","opened":1704056340000,"closed":1704056400000,"available":1704056400001,"open":1,"high":2,"low":1,"close":2,"volume":0,"source":"Bybit linear 1m"}')
    foreach($service in 'Migrator','Importer','Coordinator','WebApi'){
        $exe = Join-Path $Build "$service/Simulator.$service.exe"
        $start = [Diagnostics.ProcessStartInfo]::new($exe)
        $start.WorkingDirectory=$project
        $start.UseShellExecute=$false
        $start.CreateNoWindow=$true
        $start.RedirectStandardInput=$true
        $start.RedirectStandardOutput=$true
        $start.RedirectStandardError=$true
        $settings=$start.Environment
        $settings.Clear()
        $settings['SystemRoot']=$env:SystemRoot
        $settings['PATH']="$env:SystemRoot\System32;$env:ProgramFiles\dotnet"
        $settings['TEMP']=$settings['TMP']=$base
        $settings['CODEX_SIMULATION']='1'
        $settings['RESEARCH_LOGS']="$base/$service/logs"
        $settings['Postgres__Host']='127.0.0.1'
        $settings['Postgres__Port']=$env:RESEARCH_DB_PORT
        $settings['RESEARCH_HOME']="$base/$service"
        $settings['ARCHIVE']="$base/archive"
        $settings['BUNDLE']="$Build/WebApi/bundle.json"
        $settings['Coordinator__Address']="http://127.0.0.1:$($ports[0])"
        $settings['Codex__McpAddress']='http://127.0.0.1:8081'
        if ($service -eq 'Coordinator') {
            [IO.File]::Delete($source)
            $settings['ASPNETCORE_URLS']="http://127.0.0.1:$($ports[0])"
        }
        if ($service -eq 'WebApi') {
            [IO.File]::WriteAllText($source,(@{Application=$app;Migrations=$owner;Bls='synthetic-bls';Fred='replacement-fred'} | ConvertTo-Json))
            $settings['ASPNETCORE_URLS']="http://127.0.0.1:$($ports[1]);http://127.0.0.1:8081"
        }
        if ($service -eq 'Migrator') {
            $start.ArgumentList.Add('--check-role')
            $fixture=[IO.File]::ReadAllText($source)
            foreach ($case in 'valid','wrong-root','malformed','missing-pair','duplicate','oversized','environment','unsafe-acl') {
                try {
                    switch ($case) {
                        'wrong-root' { $start.WorkingDirectory=$base }
                        'malformed' { [IO.File]::WriteAllText($source,'{"Fred":"synthetic-fred"') }
                        'missing-pair' { [IO.File]::WriteAllText($source,(@{Migrations=$owner} | ConvertTo-Json)) }
                        'duplicate' { [IO.File]::WriteAllText($source,$fixture.Replace('{','{"Fred":"synthetic-fred",')) }
                        'oversized' { [IO.File]::WriteAllText($source,$fixture+(' '*16385)) }
                        'environment' { $settings['Fred']='synthetic-fred' }
                        'unsafe-acl' {
                            $acl=Get-Acl -LiteralPath $source
                            $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($sid,'Write','Deny'))
                            Set-Acl -LiteralPath $source -AclObject $acl
                        }
                    }
                    $probe=[Diagnostics.Process]::Start($start)
                    $services+=$probe
                    $out=$probe.StandardOutput.ReadToEndAsync()
                    $err=$probe.StandardError.ReadToEndAsync()
                    $probe.StandardInput.Close()
                    if (!$probe.WaitForExit(30000) -or (($probe.ExitCode -eq 0) -ne ($case -eq 'valid'))) {
                        throw "Unexpected startup result: $case"
                    }
                    $log=$out.GetAwaiter().GetResult()+$err.GetAwaiter().GetResult()
                    foreach ($marker in $owner.Password,$app.Password,'synthetic-fred','synthetic-bls') {
                        if ($log.Contains($marker)) { throw "Marker in startup log: $case" }
                    }
                    "PASS $case"
                } finally {
                    $start.WorkingDirectory=$project
                    $null=$settings.Remove('Fred')
                    [IO.File]::Delete($source)
                    [IO.File]::WriteAllText($source,$fixture)
                }
            }
            $start.ArgumentList.Clear()
        }
        $process=[Diagnostics.Process]::Start($start)
        $services+=$process
        $stdout=$process.StandardOutput.ReadToEndAsync()
        $stderr=$process.StandardError.ReadToEndAsync()
        if ($service -eq 'Importer') { $process.StandardInput.WriteLine([IO.File]::ReadAllText($sample)) }
        $process.StandardInput.Close()
        if ($service -in 'Migrator','Importer') {
            if (!$process.WaitForExit(30000) -or $process.ExitCode) {
                if ($process.HasExited) { $stderr.GetAwaiter().GetResult().Replace($owner.Password,'***').Replace($app.Password,'***') }
                throw "$service failed"
            }
            if ($service -eq 'Migrator') {
                $start.ArgumentList.Add('init')
                $catalog = if ($SeedDirectory) { (Resolve-Path -LiteralPath $SeedDirectory).Path } else { Join-Path $Build 'Migrator/Seed' }
                $check = 'SELECT (SELECT count(*) FROM news_publishers), (SELECT count(*) FROM news_channels), (SELECT count(*) FROM project_sources), (SELECT count(*) FROM coins), (SELECT generation FROM news_directory)'
                $before = docker exec $container psql -XAt -U research_owner -d research -c $check
                if ($before -ne '0|0|0|0|') { throw 'Expected an empty schema' }
                # Deliberately pass the dependent files first to exercise the registry.
                foreach ($file in $seedFiles) {
                    $start.ArgumentList.Add([IO.Path]::GetFileNameWithoutExtension($file))
                    $start.ArgumentList.Add((Join-Path $catalog ([IO.Path]::GetFileName($file))))
                }
                $reference = $null
                foreach ($pass in 1,2) {
                    $init = [Diagnostics.Process]::Start($start)
                    $services += $init
                    $out = $init.StandardOutput.ReadToEndAsync()
                    $err = $init.StandardError.ReadToEndAsync()
                    $init.StandardInput.Close()
                    if (!$init.WaitForExit(30000) -or $init.ExitCode) { throw 'Directory initialization failed' }
                    $after = docker exec $container psql -XAt -U research_owner -d research -c $check
                    if ($reference -and $after -cne $reference) { throw 'Repeat changed the directory' }
                    $reference = $after
                    $coins = (Get-Content -Raw -LiteralPath (Join-Path $catalog 'coins.json') | ConvertFrom-Json).rows
                    $expected = @($coins | Sort-Object rank | ForEach-Object { "$($_.rank)|$($_.cmc_id)|$($_.symbol)" })
                    $actual = docker exec $container psql -XAt -U research_owner -d research -c 'SELECT rank,cmc_id,symbol FROM coins ORDER BY rank'
                    if ($expected.Count -ne 100 -or (Compare-Object $expected $actual -SyncWindow 0 -CaseSensitive)) { throw 'Snapshot mismatch' }
                    $markets = @($coins | Where-Object { $null -ne $_.instrument_id } | Sort-Object rank |
                        ForEach-Object { "$($_.cmc_id)|$($_.instrument_id)" })
                    $bindings = @(docker exec $container psql -XAt -U research_owner -d research -c 'SELECT cmc_id,instrument_id FROM coins WHERE instrument_id IS NOT NULL ORDER BY rank')
                    if ($LASTEXITCODE -or $markets.Count -ne $bindings.Count -or
                        ($markets.Count -and (Compare-Object $markets $bindings -SyncWindow 0 -CaseSensitive))) { throw 'Instrument mismatch' }
                    "PASS instrument bindings $pass $($markets.Count)"
                    "PASS initialization $pass (publishers|channels|links|coins|generation) $after"
                }
            }
            "PASS $service"
            continue
        }
        $port=if($service -eq 'Coordinator'){$ports[0]}else{$ports[1]}
        $passed=$false
        foreach ($step in 1..32) {
            if ($process.HasExited) { break }
            try { $null=Invoke-RestMethod "http://127.0.0.1:$port/health" -TimeoutSec 1; $passed=$true; break } catch { Start-Sleep 1 }
        }
        if (!$passed) {
            if ($process.HasExited) { $stderr.GetAwaiter().GetResult().Replace($owner.Password,'***').Replace($app.Password,'***') }
            throw "$service failed"
        }
        if ($service -eq 'WebApi' -and (Invoke-WebRequest "http://127.0.0.1:$port/").StatusCode -ne 200) { throw 'Landing' }
        if (Get-ChildItem -LiteralPath $base -Recurse -File -Force | Where-Object Name -In 'web','owner','app') {
            throw 'Unexpected persistent role file'
        }
        "PASS $service"
    }
    $count=docker exec $container psql -XqAt -U research_app -d research -c 'select count(*) from candle_versions'
    if ($count -lt 1) { throw 'Import failed' }
} finally {
    foreach ($process in $services) { if (!$process.HasExited) { $process.Kill(); $process.WaitForExit() } }
    [IO.File]::Delete($source)
    foreach ($role in 'APP','OWNER','WEB') { [IO.File]::Delete((Join-Path $dir.FullName $role)) }
    $dir.Delete()
    if (docker ps -q --filter "name=^/$container$") { docker stop $container | Out-Null }
    foreach ($step in 1..30) {
        if (!(docker ps -aq --filter "volume=$volume")) { break }
        Start-Sleep -Milliseconds 200
    }
    docker volume rm $volume | Out-Null
    $target = Get-Item -Force -LiteralPath $base
    if ($target.Parent.FullName -ne [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -or
        $target.Name -notlike 'direct231-?*' -or $target.LinkType) { throw 'Unexpected test directory' }
    Remove-Item -LiteralPath $target.FullName -Recurse -Force
}
