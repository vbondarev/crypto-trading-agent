$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$id = docker ps -q --filter "label=com.docker.compose.project=$env:COMPOSE_PROJECT_NAME" --filter "label=com.docker.compose.service=web"
if (!$id) { throw 'Missing web container' }
try {
    $endpoint = docker port $id 8080/tcp
    if ($endpoint -notmatch '^127\.0\.0\.1:\d+$') { throw 'Non-loopback mapping' }
    $client = [Net.Http.HttpClient]::new([Net.Http.HttpClientHandler]@{ AllowAutoRedirect=$false; UseProxy=$false })
    $client.Timeout = [TimeSpan]::FromSeconds(3)
    for ($i=0; $i -lt 30; $i++) {
        if ((docker inspect -f '{{.State.Running}}' $id) -ne 'true') { throw 'Container stopped' }
        try {
            $response = $client.GetAsync("http://$endpoint/").GetAwaiter().GetResult()
        } catch [Net.Http.HttpRequestException] {
            Start-Sleep -Milliseconds 500
            continue
        }
        if ([int]$response.StatusCode -ne 200) { throw 'HTTP status mismatch' }
        if (-not $response.Content.ReadAsStringAsync().Result.Contains('id="sol-research-ui"')) {
            throw 'Landing marker missing'
        }
        Write-Host "Landing OK: $id"
        return
    }
    throw 'Readiness timeout'
} finally {
    if ($client) { $client.Dispose() }
}
