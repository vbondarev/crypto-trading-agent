param([switch]$Export)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if ($env:CODEX_SIMULATION -ne '1' -or $env:POSTGRES_OWNER_FILE -or $env:POSTGRES_APP_FILE -or $env:POSTGRES_PORT) {
    throw 'Expected isolated test environment'
}
$dir = [IO.Directory]::CreateTempSubdirectory('landing-test-')
$app = @{ Username='research_app'; Password=[Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32)) }
$owner = @{ Username='research_owner'; Password=[Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32)) }
foreach ($role in 'OWNER','APP','WEB') {
    $file = Join-Path $dir.FullName $role
    $projection = if ($role -eq 'OWNER') { $owner } else { $app }
    [IO.File]::WriteAllText($file,($projection | ConvertTo-Json -Compress))
    if (!$IsWindows) { chmod 444 $file }
    Set-Item "Env:POSTGRES_${role}_FILE" $file
    if ($Export) { "POSTGRES_${role}_FILE=$file" >> $env:GITHUB_ENV }
}
do {
    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    try {
        $listener.Start()
        $env:RESEARCH_DB_PORT = $listener.LocalEndpoint.Port
    } finally { $listener.Stop() }
} while ($env:RESEARCH_DB_PORT -in @($env:RESEARCH_PORT,'58195') -or (Get-Content landing.env) -match "=$($env:RESEARCH_DB_PORT)$")
if ($Export) { "RESEARCH_DB_PORT=$env:RESEARCH_DB_PORT" >> $env:GITHUB_ENV }
if (!(docker image ls postgres:16-alpine --quiet)) {
    docker pull postgres:16-alpine | Out-Host
}
