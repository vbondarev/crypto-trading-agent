param([string]$Cache, [string]$ctx, [string]$role, [string]$archive)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
. "$PSScriptRoot/policy.ps1"
$file = if ($role -eq 'coordinator') { 'Codex.Dockerfile' } else { 'Dockerfile' }
$target = if ($role -in 'migrator','importer') { @('--target',$role) } else { @() }
function Invoke-ImageBuild([string[]]$CacheOptions) {
    $PSNativeCommandUseErrorActionPreference = $false
    $log = docker buildx build --platform linux/amd64 --provenance=false --progress=plain @target @CacheOptions `
        --output "type=oci,dest=$archive" -f "$ctx/src/Simulator.WebApi/$file" $ctx 2>&1
    $code = $LASTEXITCODE
    $log | Where-Object { "$_" -match '^#\d+ (CACHED|DONE|.*RUN dotnet restore)' } | Write-Host
    if (!$code) { return $true }
    if ($CacheOptions.Count -and (Test-CacheFailure $log)) {
        return $false
    }
    throw "Landing image build failed role=$role buildx=$code $(Get-BuildFailureSummary $log)"
}
$opts = @()
if ($Cache -ne 'off') { $opts += "--cache-from=type=gha,scope=$role-amd64" }
if ($Cache -eq 'write') {
    if ($env:GITHUB_REF -ne 'refs/heads/main') { throw 'Cache export restricted to main' }
    $opts += "--cache-to=type=gha,scope=$role-amd64,mode=max,ignore-error=true"
}
if (!(Invoke-ImageBuild $opts)) {
    Write-Warning 'Cache unavailable. Retrying without cache.'
    $null = Invoke-ImageBuild @()
}
$info = & "$PSScriptRoot/audit.ps1" $archive $ctx -Role $role
# Классическое хранилище Docker на облачном исполнителе не всегда поддерживает загрузку архива OCI.
# Преобразуем только копию для службы Docker, исходный архив выпуска сохраняем.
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
if ($role -eq 'coordinator') {
    docker run --rm --entrypoint codex $image --version | Write-Host
}
[pscustomobject]@{ Role=$role; Hash=$info.Archive; Digest=$info.Manifest; Image=$image }
