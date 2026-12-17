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
if (!$env:RESEARCH_PORT -or $env:RESEARCH_PORT -eq '58195') { $env:RESEARCH_PORT = '58095' }
try {
    docker compose up -d --no-build --pull never
    & "$PSScriptRoot/ready.ps1"
} finally {
    docker compose down -v
}
if ($env:GITHUB_OUTPUT) { "archive=$pair" >> $env:GITHUB_OUTPUT }
