param([ValidateSet('read','write','off')][string]$Cache = 'off')
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$dir = Join-Path ([IO.Path]::GetTempPath()) "landing-$([guid]::NewGuid())"
$ctx = Join-Path $dir 'context'
$pair = Join-Path $dir 'pair'
New-Item $pair -ItemType Directory -Force | Out-Null
& "$PSScriptRoot/prep.ps1" $ctx
$script = "$PSScriptRoot/image.ps1"
$images = @('landing','coordinator' | ForEach-Object -Parallel {
    $ErrorActionPreference = 'Stop'
    & $using:script $using:Cache $using:ctx $_ (Join-Path $using:pair "$_.tar")
})
if ($images.Count -ne 2) { throw 'Incomplete pair' }
foreach ($item in $images) {
    $item | Format-List | Out-Host
    if ($env:GITHUB_OUTPUT) {
        $prefix = if ($item.Role -eq 'landing') { '' } else { 'codex_' }
        "${prefix}hash=$($item.Hash)","${prefix}digest=$($item.Digest)","${prefix}image=$($item.Image)" >> $env:GITHUB_OUTPUT
    }
}
$env:WEB_IMAGE = "pair-web:$([guid]::NewGuid())"
docker tag ($images | Where-Object Role -eq 'landing').Image $env:WEB_IMAGE
$env:COORDINATOR_IMAGE = "pair-codex:$([guid]::NewGuid())"
docker tag ($images | Where-Object Role -eq 'coordinator').Image $env:COORDINATOR_IMAGE
$env:COMPOSE_PROJECT_NAME = "pair-$([guid]::NewGuid())"
$env:CODEX_SIMULATION = '1'
if ($null -eq $env:RESEARCH_PORT) {
    $listener = [Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback, 0)
    try {
        $listener.Start()
        $env:RESEARCH_PORT = $listener.LocalEndpoint.Port
    } finally { $listener.Stop() }
}
& "$PSScriptRoot/ready.ps1" -Mode TestStart
try {
    & "$PSScriptRoot/ready.ps1"
} finally {
    & "$PSScriptRoot/ready.ps1" -Mode TestCleanup
}
if ($env:GITHUB_OUTPUT) { "archive=$pair" >> $env:GITHUB_OUTPUT }
