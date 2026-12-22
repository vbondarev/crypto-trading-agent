function Initialize-ResearchCluster([string]$Volume) {
    if ($Volume -cnotmatch '\A(?:research195|research-ci|research195tests|research207tests|research197-check|pair-[0-9a-f-]{36})_pgdata\z') {
        throw 'Unexpected volume'
    }
    $image = 'postgres:16-alpine'
    $argsCommon = @('run','--rm','--network','none','--pull','never')
    $mount = "type=volume,src=$Volume,dst=/var/lib/postgresql/data"
    $state = docker @argsCommon --mount "$mount,readonly" $image sh -ec 'cd /var/lib/postgresql/data; if [ -z "$(ls -A)" ]; then echo empty; elif [ -f cluster/PG_VERSION ] && [ "$(cat cluster/PG_VERSION)" = 16 ] && [ -d space ] && [ ! -e bootstrap ]; then echo existing; else exit 12; fi'
    if ($LASTEXITCODE -ne 0) { throw 'Unexpected database state' }
    if ($state -ceq 'existing') { return }
    if ($state -cne 'empty') { throw 'Database initialization refused' }
    $init = (Resolve-Path "$PSScriptRoot/../../docker/init.sh").Path
    docker @argsCommon --mount $mount --mount "type=bind,src=$init,dst=/init.sh,readonly" `
        --mount "type=bind,src=$env:POSTGRES_OWNER_FILE,dst=/run/secrets/owner,readonly" `
        --mount "type=bind,src=$env:POSTGRES_APP_FILE,dst=/run/secrets/app,readonly" `
        --entrypoint sh $image /init.sh *> $null
    if ($LASTEXITCODE) { throw 'Database initialization failed' }
}
