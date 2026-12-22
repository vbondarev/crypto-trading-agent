param([Parameter(Mandatory)][string]$LegacyMigrator,[Parameter(Mandatory)][string]$Migrator,[Parameter(Mandatory)][string]$Importer)
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$true
$root=[IO.Directory]::CreateTempSubdirectory('old231-')
$project="pair-$([guid]::NewGuid())"
$volume="${project}_pgdata"
$db="$project-postgres"
$network="$project-internal"
. "$PSScriptRoot/bootstrap.ps1"
foreach ($image in $LegacyMigrator,$Migrator,$Importer) {
    if ($image -cnotmatch '^sha256:[a-f0-9]{64}$') {throw 'Expected immutable test images'}
}
$env:CODEX_SIMULATION='1'
. "$PSScriptRoot/test-env.ps1"
$owner = Get-Content -Raw $env:POSTGRES_OWNER_FILE | ConvertFrom-Json
$app = Get-Content -Raw $env:POSTGRES_APP_FILE | ConvertFrom-Json
$legacy = git show 60dc7003080f483e087277b1b90efb0c286a66cf:docker/init.sh
[IO.File]::WriteAllText("$($root.FullName)/init.sh",($legacy -join "`n")+"`n")
[IO.File]::WriteAllText("$($root.FullName)/owner",$owner.Password)
[IO.File]::WriteAllText("$($root.FullName)/app",$app.Password)
$mount="type=volume,src=$volume,dst=/var/lib/postgresql/data"
$common=@('run','-d','--rm','--name',$db,'--network',$network,'--network-alias','db','--mount',$mount,'-e','PGDATA=/var/lib/postgresql/data/cluster')
function Start-SyntheticDatabase([switch]$Legacy) {
    if ($Legacy) {
        docker @common --mount "type=bind,src=$($root.FullName)/init.sh,dst=/docker-entrypoint-initdb.d/10-roles.sh,readonly" `
            --mount "type=bind,src=$($root.FullName)/app,dst=/run/secrets/app,readonly" `
            --mount "type=bind,src=$($root.FullName)/owner,dst=/run/secrets/owner,readonly" `
            -e POSTGRES_USER=research_owner -e POSTGRES_DB=research -e POSTGRES_PASSWORD_FILE=/run/secrets/owner postgres:16-alpine | Out-Null
    } else {
        Initialize-ResearchCluster $volume
        docker @common --entrypoint gosu postgres:16-alpine postgres postgres | Out-Null
    }
    docker exec $db sh -ec 'for i in $(seq 1 40); do if pg_isready -h 127.0.0.1 -U research_owner -d research -q; then exit 0; fi; sleep 1; done; exit 1'
}
function Invoke-RoleCheck([string]$File,[string]$Role,[string]$Image,[bool]$Valid) {
    $PSNativeCommandUseErrorActionPreference=$false
    $output=docker run --rm --network $network --mount "type=bind,src=$File,dst=/run/secrets/$Role,readonly" $Image --check-role 2>&1
    if (($LASTEXITCODE -eq 0) -ne $Valid -or "$output".Contains($app.Password) -or "$output".Contains($owner.Password) -or "$output".Contains('wrong-marker')) { throw "Role verification failed $Role" }
}
function Get-Checkpoint {
    docker exec $db psql -XqAt -U research_owner -d research -c "SELECT md5(row_to_json(r)::text),md5(row_to_json(n)::text),has_schema_privilege('research_app','public','CREATE'),(SELECT count(*) FROM `"__EFMigrationsHistory`") FROM research_runs r JOIN research_news n ON n.run_id=r.id"
}
try {
    docker network create --internal $network | Out-Null
    docker volume create $volume | Out-Null
    Start-SyntheticDatabase -Legacy
    docker run --rm --network $network --mount "type=bind,src=$env:POSTGRES_OWNER_FILE,dst=/run/secrets/owner,readonly" $LegacyMigrator
    $sql="INSERT INTO accounts(codex_owner_key,created_at) VALUES('synthetic',now());
INSERT INTO instruments(exchange,market,symbol) VALUES('Bybit','linear','SOLUSDT');
INSERT INTO research_runs(id,profile_id,account_id,instrument_id,version,request_key,fingerprint,status,instruction_version,methodology_version,api_version,results,active,is_probe,cancelling,context_read,generation,sequence_no,stage,created_at,finished_at) SELECT gen_random_uuid(),gen_random_uuid(),a.id,i.id,1,'test','test','Completed','test','test','v3-events','{}',false,false,false,true,1,3,2,now(),now() FROM accounts a CROSS JOIN instruments i WHERE a.codex_owner_key='synthetic' AND i.exchange='Bybit' AND i.market='linear' AND i.symbol='SOLUSDT';
INSERT INTO research_news(run_id,sources,evidence,report,digest) SELECT id,'Fed','{}','{}',upper(encode(sha256(convert_to('{}','UTF8')),'hex')) FROM research_runs;"
    $sql | docker exec -i $db psql -XqAt -U research_owner -d research -v ON_ERROR_STOP=1
    $before=Get-Checkpoint
    if ($before -notmatch '^[a-f0-9]{32}\|[a-f0-9]{32}\|f\|3$') {throw 'Invalid reference'}
    docker stop $db | Out-Null
    Start-SyntheticDatabase
    foreach ($role in 'app','owner') {
        $login = if ($role -eq 'app') { $app.Username } else { $owner.Username }
        $image = if ($role -eq 'app') { $Importer } else { $Migrator }
        [IO.File]::WriteAllText("$($root.FullName)/invalid",(@{Username=$login;Password='wrong-marker'} | ConvertTo-Json))
        Invoke-RoleCheck "$($root.FullName)/invalid" $role $image $false
    }
    if ((Get-Checkpoint) -cne $before) {throw 'Modified database after refused transition'}
    docker stop $db | Out-Null
    Start-SyntheticDatabase -Legacy
    if ((Get-Checkpoint) -cne $before) {throw 'Rollback mismatch'}
    docker stop $db | Out-Null
    foreach ($file in 'app','owner','invalid','init.sh') {[IO.File]::Delete((Join-Path $root.FullName $file))}
    foreach ($pass in 1,2) {
        Start-SyntheticDatabase
        Invoke-RoleCheck $env:POSTGRES_APP_FILE app $Importer $true
        Invoke-RoleCheck $env:POSTGRES_OWNER_FILE owner $Migrator $true
        docker run --rm --network $network --mount "type=bind,src=$env:POSTGRES_OWNER_FILE,dst=/run/secrets/owner,readonly" $Migrator
        $expected=$before -replace '\|3$','|4'
        if ((Get-Checkpoint) -cne $expected) {throw 'Report, privilege or migration mismatch'}
        $sample='{"symbol":"SOLUSDT","opened":1704056340000,"closed":1704056400000,"available":1704056400001,"open":1,"high":2,"low":1,"close":2,"volume":0,"source":"Bybit linear 1m"}'
        $sample | docker run --rm -i --network $network --mount "type=bind,src=$env:POSTGRES_APP_FILE,dst=/run/secrets/app,readonly" $Importer
        if ((Get-Checkpoint) -cne $expected) {throw 'Report changed after import'}
        docker stop $db | Out-Null
    }
    'Old volume, refused passwords, rollback, report, restart twice PASS'
} finally {
    if ((docker ps --format '{{.Names}}') -ccontains $db) { docker stop $db | Out-Null }
    docker network rm $network | Out-Null
    docker volume rm $volume | Out-Null
    foreach ($file in 'app','owner','invalid','init.sh') {[IO.File]::Delete((Join-Path $root.FullName $file))}
    foreach ($name in 'APP','OWNER','WEB') { [IO.File]::Delete((Join-Path $dir.FullName $name)) }
    $dir.Delete()
    $root.Delete()
}
