param([Parameter(Mandatory)][string]$LegacyMigrator,[Parameter(Mandatory)][string]$Migrator,[Parameter(Mandatory)][string]$Importer,[Parameter(Mandatory)][string]$Web,[Parameter(Mandatory)][string]$Coordinator)
$ErrorActionPreference='Stop'
$PSNativeCommandUseErrorActionPreference=$true
$root=[IO.Directory]::CreateTempSubdirectory('old231-')
$project="pair-$([guid]::NewGuid())"
$volume="${project}_pgdata"
$db="$project-postgres"
$network="$project-internal"
. "$PSScriptRoot/bootstrap.ps1"
foreach ($image in $LegacyMigrator,$Migrator,$Importer,$Web,$Coordinator) {
    if ($image -cnotmatch '^sha256:[a-f0-9]{64}$') {throw 'Expected immutable test images'}
}
$env:CODEX_SIMULATION='1'
. "$PSScriptRoot/test-env.ps1"
$inputs = Join-Path $root.FullName 'synthetic'
New-SyntheticFixture $inputs
$settingsMount = "type=bind,src=$inputs/appsettings.json,dst=/app/appsettings.json,readonly"
$seedMount = "type=bind,src=$inputs/Seed,dst=/seed,readonly"
$bundleMount = "type=bind,src=$inputs/bundle.json,dst=/app/bundle.json,readonly"
$owner = Get-Content -Raw $env:POSTGRES_OWNER_FILE | ConvertFrom-Json
$app = Get-Content -Raw $env:POSTGRES_APP_FILE | ConvertFrom-Json
$legacy = git show 60dc7003080f483e087277b1b90efb0c286a66cf:docker/init.sh
[IO.File]::WriteAllText("$($root.FullName)/init.sh",($legacy -join "`n")+"`n")
[IO.File]::WriteAllText("$($root.FullName)/owner",$owner.Password)
[IO.File]::WriteAllText("$($root.FullName)/app",$app.Password)
$mount="type=volume,src=$volume,dst=/var/lib/postgresql/data"
$common=@('run','-d','--rm','--name',$db,'--network',$network,'--network-alias','db','--mount',$mount,'-e','PGDATA=/var/lib/postgresql/data/cluster')
function Start-SyntheticDatabase([switch]$Legacy, [string]$Storage=$volume) {
    if ($Legacy) {
        docker @common --mount "type=bind,src=$($root.FullName)/init.sh,dst=/docker-entrypoint-initdb.d/10-roles.sh,readonly" `
            --mount "type=bind,src=$($root.FullName)/app,dst=/run/secrets/app,readonly" `
            --mount "type=bind,src=$($root.FullName)/owner,dst=/run/secrets/owner,readonly" `
            -e POSTGRES_USER=research_owner -e POSTGRES_DB=research -e POSTGRES_PASSWORD_FILE=/run/secrets/owner postgres:16-alpine | Out-Null
    } else {
        Initialize-ResearchCluster $Storage
        docker @common --entrypoint gosu postgres:16-alpine postgres postgres | Out-Null
    }
    docker exec $db sh -ec 'for i in $(seq 1 40); do if pg_isready -h 127.0.0.1 -U research_owner -d research -q; then exit 0; fi; sleep 1; done; exit 1'
}
function Invoke-RoleCheck([string]$File,[string]$Role,[string]$Image,[bool]$Valid) {
    $PSNativeCommandUseErrorActionPreference=$false
    $output=docker run --rm --network $network --mount $settingsMount --mount "type=bind,src=$File,dst=/run/secrets/$Role,readonly" $Image --check-role 2>&1
    if (($LASTEXITCODE -eq 0) -ne $Valid -or "$output".Contains($app.Password) -or "$output".Contains($owner.Password) -or "$output".Contains('wrong-marker')) { throw "Role verification failed $Role" }
}
function Test-PreviousReport {
    $webId=$coordId=$null
    try {
        $coordId=docker run --rm -d --network $network --network-alias coordinator -e CODEX_SIMULATION=1 --mount $settingsMount $Coordinator
        $webId=docker run --rm -d --network $network --network-alias web -e CODEX_SIMULATION=1 --mount $settingsMount --mount $bundleMount `
            --mount "type=bind,src=$env:POSTGRES_WEB_FILE,dst=/run/secrets/web,readonly" $Web
        $run=docker exec $db psql -XqAt -U research_owner -d research -c "SELECT replace(id::text,'-','') FROM research_runs"
        @'
import http.cookiejar,json,sys,time,urllib.request
origin="http://127.0.0.1:8080"
client=urllib.request.build_opener(urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))
headers={"Origin":origin,"X-Research-Auth":"1"}
def call(path,method="POST"):
    request=urllib.request.Request(origin+"/api/v1/"+path,headers=headers,method=method)
    with client.open(request,timeout=4) as reply:
        return json.load(reply)
for attempt in range(45):
    try:
        login=call("auth/begin")
        break
    except OSError:
        if attempt==44: raise
        time.sleep(1)
headers["X-Research-Attempt"]=login["attempt"]
assert call("auth/poll")["connected"]
old=call("research/"+sys.argv[1]+"/events","GET")
assert old["summary"]=="legacy" and old["explanation"]=="prior" and "roles" not in old
'@ | docker run --rm -i --network "container:$webId" --cap-drop ALL --security-opt no-new-privileges python:3.12-bookworm python - $run
        'Web API reopened legacy report PASS'
    } finally {
        foreach ($id in $webId,$coordId) {
            if ($id -cmatch '^[a-f0-9]{64}$') {docker stop $id | Out-Null}
        }
    }
}
function Get-Checkpoint {
    docker exec $db psql -XqAt -U research_owner -d research -c "SELECT md5(row_to_json(r)::text),md5(row_to_json(n)::text),has_schema_privilege('research_app','public','CREATE'),(SELECT count(*) FROM `"__EFMigrationsHistory`") FROM research_runs r JOIN research_news n ON n.run_id=r.id"
}
try {
    docker network create --internal $network | Out-Null
    docker volume create $volume | Out-Null
    Start-SyntheticDatabase -Legacy
    docker run --rm --network $network --mount $settingsMount --mount "type=bind,src=$env:POSTGRES_OWNER_FILE,dst=/run/secrets/owner,readonly" $LegacyMigrator
    $report='{"start":1,"end":2,"coverage":[],"events":[],"summary":"legacy","acquisition":null}'
    $digest=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($report)))
    $sql="INSERT INTO accounts(codex_owner_key,created_at) VALUES('fixture:ci',now());
INSERT INTO instruments(exchange,market,symbol) VALUES('Bybit','linear','SOLUSDT');
INSERT INTO research_runs(id,profile_id,account_id,instrument_id,version,request_key,fingerprint,status,instruction_version,methodology_version,api_version,results,active,is_probe,cancelling,context_read,generation,sequence_no,stage,created_at,finished_at) SELECT gen_random_uuid(),gen_random_uuid(),a.id,i.id,1,'test','test','MarketReady','test','test','v3-events','{}',false,false,false,true,1,3,2,now(),now() FROM accounts a CROSS JOIN instruments i WHERE a.codex_owner_key='fixture:ci' AND i.exchange='Bybit' AND i.market='linear' AND i.symbol='SOLUSDT';
UPDATE research_runs SET market_digest='market';
INSERT INTO market_results(run_id,calculation_digest,calculation,calculated_at,snapshot,accepted_at) SELECT id,'market','{}',now(),'{}',now() FROM research_runs;
INSERT INTO research_changes(version,run_id,recorded_at,state) SELECT 1,id,now(),json_build_object('id',replace(id::text,'-',''),'conditions',json_build_object('symbol','SOLUSDT','side','LONG','start','2024-01-01T00:00:00Z','end','2024-01-02T00:00:00Z','deposit',50,'capital',500,'leverage',5,'reinvest',0,'gain',0,'loss',0,'sensitivity',50),'instructionVersion','test','active',false,'state','Рынок завершён','version',1,'newsDigest','$digest','newsConclusion','prior')::text FROM research_runs;
INSERT INTO research_news(run_id,sources,evidence,report,digest) SELECT id,'Fed','{}','$report','$digest' FROM research_runs;"
    $sql | docker exec -i $db psql -XqAt -U research_owner -d research -v ON_ERROR_STOP=1
    $before=Get-Checkpoint
    if ($before -notmatch '^[a-f0-9]{32}\|[a-f0-9]{32}\|f\|4$') {throw 'Invalid reference'}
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
    Start-SyntheticDatabase
    Invoke-RoleCheck $env:POSTGRES_APP_FILE app $Importer $true
    Invoke-RoleCheck $env:POSTGRES_OWNER_FILE owner $Migrator $true
    $ownerMount = "type=bind,src=$env:POSTGRES_OWNER_FILE,dst=/run/secrets/owner,readonly"
    foreach ($mode in 'schema','init') {
        $PSNativeCommandUseErrorActionPreference = $false
        $arguments = if ($mode -eq 'schema') { @($Migrator) } else { @('--mount',$seedMount,$Migrator,'init','--directory','/seed') }
        $null = docker run --rm --network $network --mount $ownerMount --mount $settingsMount @arguments 2>&1
        $result = $LASTEXITCODE
        $PSNativeCommandUseErrorActionPreference = $true
        if ($result -ne 1 -or (Get-Checkpoint) -cne $before) { throw 'Legacy database must be refused without changes' }
    }
    docker stop $db | Out-Null
    # Второй одноразовый проект тестирует только новую схему.
    $fresh = "pair-$([guid]::NewGuid())_pgdata"
    docker volume create $fresh | Out-Null
    $mount="type=volume,src=$fresh,dst=/var/lib/postgresql/data"
    $common=@('run','-d','--rm','--name',$db,'--network',$network,'--network-alias','db','--mount',$mount,'-e','PGDATA=/var/lib/postgresql/data/cluster')
    foreach ($pass in 1,2) {
        Start-SyntheticDatabase -Storage $fresh
        docker run --rm --network $network --mount $ownerMount --mount $settingsMount $Migrator
        $history = docker exec $db psql -XAt -U research_owner -d research -c $migrationQuery
        if ($history -cne $migrationHistory) { throw 'Unexpected migration history' }
        docker run --rm --network $network --mount $ownerMount --mount $settingsMount --mount $seedMount $Migrator init --directory /seed
        Assert-SeedCoins (docker exec $db psql -XAt -U research_owner -d research -c $coinsQuery) "$inputs/Seed"
        if ($pass -eq 1) {
            $sql | docker exec -i $db psql -XqAt -U research_owner -d research -v ON_ERROR_STOP=1
            $expected = Get-Checkpoint
            if ($expected -notmatch '\|f\|1$') { throw 'Unexpected migration count or privileges' }
        }
        if ((Get-Checkpoint) -cne $expected) { throw 'Previous report changed' }
        Test-PreviousReport
        docker stop $db | Out-Null
    }
    'Legacy refusal, clean installation and restart PASS'
} finally {
    if ((docker ps --format '{{.Names}}') -ccontains $db) { docker stop $db | Out-Null }
    docker network rm $network | Out-Null
    if ($fresh) { docker volume rm $fresh | Out-Null }
    docker volume rm $volume | Out-Null
    foreach ($file in 'app','owner','invalid','init.sh') {[IO.File]::Delete((Join-Path $root.FullName $file))}
    foreach ($name in 'APP','OWNER','WEB') { [IO.File]::Delete((Join-Path $dir.FullName $name)) }
    $dir.Delete()
    foreach ($table in $seedTables) { [IO.File]::Delete("$inputs/Seed/$table.json") }
    [IO.Directory]::Delete("$inputs/Seed")
    foreach ($name in 'appsettings.json','bundle.json') { [IO.File]::Delete("$inputs/$name") }
    [IO.Directory]::Delete($inputs)
    $root.Delete()
}
