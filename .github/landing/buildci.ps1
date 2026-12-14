param([ValidateSet('read','write','off')][string]$Cache = 'off')
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
. "$PSScriptRoot/policy.ps1"
$dir = Join-Path ([IO.Path]::GetTempPath()) "landing-$([guid]::NewGuid())"
$ctx = Join-Path $dir 'context'
$archive = Join-Path $dir 'landing.tar'
& "$PSScriptRoot/prep.ps1" $ctx

function Invoke-ImageBuild([string[]]$CacheOptions) {
    $PSNativeCommandUseErrorActionPreference = $false
    $log = docker buildx build --platform linux/amd64 --provenance=false --progress=plain @CacheOptions `
        --output "type=oci,dest=$archive" -f "$ctx/src/Simulator.WebApi/Dockerfile" $ctx 2>&1
    $code = $LASTEXITCODE
    $log | Where-Object { "$_" -match '^#\d+ (CACHED|DONE|.*RUN dotnet restore)' } | Write-Host
    if (!$code) { return $true }
    if ($CacheOptions.Count -and (Test-CacheFailure $log)) {
        return $false
    }
    throw 'Landing image build failed'
}
$opts = @()
if ($Cache -ne 'off') { $opts += '--cache-from=type=gha,scope=landing-amd64' }
if ($Cache -eq 'write') {
    if ($env:GITHUB_REF -ne 'refs/heads/main') { throw 'Cache export restricted to main' }
    $opts += '--cache-to=type=gha,scope=landing-amd64,mode=max,ignore-error=true'
}
if (!(Invoke-ImageBuild $opts)) {
    Write-Warning 'Cache unavailable. Retrying without cache.'
    $null = Invoke-ImageBuild @()
}
$info = & "$PSScriptRoot/audit.ps1" $archive $ctx
# Hosted runners can use classic Docker storage, which cannot load an OCI
# archive directly. Convert only for the daemon, never the release archive.
if ($IsLinux) {
    $tag = "landing-probe:$([guid]::NewGuid())"
    skopeo copy "oci-archive:$archive" "docker-daemon:$tag" | Out-Null
    $image = docker image inspect $tag --format '{{.Id}}'
} else {
    $loaded = (docker load -i $archive | Out-String).Trim()
    if ($loaded -notmatch '^Loaded image ID: (sha256:[a-f0-9]{64})$') { throw 'Unexpected Docker import' }
    $image = $Matches[1]
}
if ($image -notin $info.Manifest,$info.Config) { throw 'Image identity mismatch' }
& "$PSScriptRoot/smoke.ps1" $image

if ($env:GITHUB_OUTPUT) {
    "archive=$archive","hash=$($info.Archive)","digest=$($info.Manifest)","image=$image" >> $env:GITHUB_OUTPUT
}
$info
