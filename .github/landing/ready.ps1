$ErrorActionPreference = 'Stop'
$port = $env:RESEARCH_PORT ?? "58095"
foreach ($i in 1..40) {
    try {
        $null = Invoke-RestMethod "http://127.0.0.1:$port/health" -TimeoutSec 2
        docker compose exec -T coordinator bash -c 'exec 3<>/dev/tcp/localhost/8080; printf "GET /health HTTP/1.0\r\n\r\n" >&3; head -1 <&3 | grep "200"'
        if (!$LASTEXITCODE) { return }
    } catch { }
    Start-Sleep 1
}
throw 'Compose readiness timeout'
