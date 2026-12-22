$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$env:CODEX_SIMULATION = '1'
. "$PSScriptRoot/bootstrap.ps1"
$volume = "pair-$([guid]::NewGuid())_pgdata"
$container = "test-$volume"
. "$PSScriptRoot/test-env.ps1"
try {
    docker volume create $volume | Out-Null
    Initialize-ResearchCluster $volume
    foreach ($attempt in 1,2) {
        Initialize-ResearchCluster $volume
        docker run --rm -d --name $container --network none --mount "type=volume,src=$volume,dst=/var/lib/postgresql/data" `
            -e PGDATA=/var/lib/postgresql/data/cluster --entrypoint gosu postgres:16-alpine postgres postgres | Out-Null
        try {
            docker exec $container sh -ec 'for i in 1 2 3 4 5; do if pg_isready -U research_owner -d research; then exit 0; fi; sleep 1; done; exit 1'
            $sql = if ($attempt -eq 1) { 'CREATE TABLE probe AS SELECT 47 AS id; GRANT SELECT ON probe TO research_app;' } else { 'SELECT id FROM probe;' }
            $sql | docker exec -i $container psql -XqAt -v ON_ERROR_STOP=1 -U research_owner -d research
            $value = docker exec $container psql -XqAt -U research_app -d research -c "SELECT id,has_schema_privilege(current_user,'public','CREATE') FROM probe"
            if ($value -cne '47|f') { throw 'Role or persistence mismatch' }
            $info = (docker inspect $container | ConvertFrom-Json)[0]
            if ($info.Mounts.Count -ne 1 -or $info.Mounts[0].Name -ne $volume) { throw 'Unexpected DB mount' }
        } finally { docker stop $container | Out-Null }
    }
} finally {
    docker volume rm $volume | Out-Null
    foreach ($role in 'APP','OWNER','WEB') { [IO.File]::Delete((Join-Path $dir.FullName $role)) }
    $dir.Delete()
}
