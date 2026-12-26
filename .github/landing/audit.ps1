using namespace System.IO
using namespace System.Security.Cryptography
using namespace System.Formats.Tar
param([Parameter(Mandatory)][string]$Archive, [Parameter(Mandatory)][string]$Context, [ValidateSet('landing','coordinator','migrator','importer')][string]$Role='landing')
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/policy.ps1"

# Идентификаторы слоёв linux/amd64 из закреплённого образа ASP.NET. Проверять вместе с FROM.
$base = @(
    '3c7800c452bd4c947dec045a278222202f8c9ab67626452146456aa02ca85676'
    '2faec1a7ba5675d02a8054de36490762767e2835908df06b02bb211480fea98c'
    '6967096e8a418d11ee6d716b16cbfd45488e673de4fe0f966960598ecf93835f'
    'a3e6194cffaff9c97188eef7e7405cdd187f8d9b1fc64ba71a504f0d5e0e2441'
    'ce1f2ad9ea10165647431a544f14ba6f49bcf638f7210fa93d09032774d62bc8'
    '997eb17e7ba4faf96017c0f8e37afbba1e963da93cf29e4b67873d8cb1d8c889'
    '7404210c7b2d7b79e34bd1f40c34e63e42d4dcfe02606140706137299a3e5925'
)
function Get-Digest([byte[]]$Data) {
    'sha256:' + [Convert]::ToHexString([SHA256]::HashData($Data)).ToLowerInvariant()
}
function Read-Entry($Entry) {
    $buffer = [MemoryStream]::new()
    if ($Entry.DataStream) { $Entry.DataStream.CopyTo($buffer) }
    return ,$buffer.ToArray()
}
function Read-Json([byte[]]$Data) {
    $text = [Text.Encoding]::UTF8.GetString($Data)
    Assert-PublicText $text
    $text | ConvertFrom-Json -AsHashtable
}
$blobs = @{}
$reader = [TarReader]::new([File]::OpenRead($Archive))
try {
    while ($entry = $reader.GetNextEntry()) {
        if ($entry.EntryType -eq 'Directory') { continue }
        if ($entry.EntryType -notin 'RegularFile','V7RegularFile') { throw 'Unexpected OCI entry' }
        $bytes = Read-Entry $entry
        switch -Regex ($entry.Name) {
            '^blobs/sha256/([a-f0-9]{64})$' {
                $digest = Get-Digest $bytes
                if ($digest -cne "sha256:$($Matches[1])") { throw 'Invalid OCI blob' }
                $blobs.Add($digest,$bytes)
            }
            '^index\.json$' { $index = Read-Json $bytes }
            '^(manifest\.json|oci-layout)$' { $null = Read-Json $bytes }
            default { throw 'Unexpected archive member' }
        }
    }
} finally { $reader.Dispose() }
if ($index.manifests.Count -ne 1) { throw 'Single manifest required' }
$manifestDigest = $index.manifests[0].digest
$manifest = Read-Json $blobs[$manifestDigest]
$config = Read-Json $blobs[$manifest.config.digest]
$app = @{landing='Simulator.WebApi'; coordinator='Simulator.Coordinator'; migrator='Simulator.Migrator'; importer='Simulator.Importer'}[$Role]
if ($config.config.Cmd.Count -or $config.os -ne 'linux' -or $config.architecture -ne 'amd64' -or
    $config.config.Entrypoint.Count -ne 2 -or $config.config.Entrypoint[0] -cne 'dotnet' -or
    $config.config.Entrypoint[1] -cne "$app.dll" -or
    $config.config.User -ne '1654' -or $manifest.layers.Count -lt ($base.Count + 1) -or
    $config.rootfs.diff_ids.Count -ne $manifest.layers.Count -or
    $blobs.Count -ne ($manifest.layers.Count + 2)) { throw 'Invalid image layout' }

$expected = @($app,"$app.dll","$app.runtimeconfig.json","$app.deps.json",
    'Simulator.Hosting.dll','Simulator.Contracts.dll','Serilog.dll','appsettings.json',
    'OpenTelemetry.dll','OpenTelemetry.Api.dll','OpenTelemetry.Api.ProviderBuilderExtensions.dll')
if ($Role -in 'landing','coordinator') { $expected += "$app.staticwebassets.endpoints.json" }
if ($Role -eq 'coordinator') {
    $expected += 'Incursa.OpenAI.Codex.dll'
} else {
    $expected += 'Simulator.Persistence.dll','Simulator.Application.dll','Simulator.Core.dll','Simulator.DatabaseHosting.dll',
        'Microsoft.EntityFrameworkCore.dll','Microsoft.EntityFrameworkCore.Abstractions.dll','Microsoft.EntityFrameworkCore.Relational.dll',
        'Npgsql.dll','Npgsql.EntityFrameworkCore.PostgreSQL.dll'
}
if ($Role -eq 'migrator') { $expected += $seedFiles }
if ($Role -eq 'landing') { $expected += 'Microsoft.Extensions.Caching.Hybrid.dll' }
$allowed = @($expected | ForEach-Object { "app/$_" })
if ($Role -eq 'coordinator') {
    $allowed += 'usr/local/bin/codex','usr/local/bin/codex-code-mode-host'
} elseif ($Role -eq 'landing') {
    $allowed += 'app/bundle.json'
    $allowed += @($staticFiles | ForEach-Object { "app/wwwroot/$_" })
}
$seen = @{}
for ($i=0; $i -lt $manifest.layers.Count; $i++) {
    $compressed = [MemoryStream]::new($blobs[$manifest.layers[$i].digest])
    $gzip = [Compression.GzipStream]::new($compressed,[Compression.CompressionMode]::Decompress)
    $stream = [MemoryStream]::new()
    try { $gzip.CopyTo($stream) } finally { $gzip.Dispose() }
    $id = Get-Digest $stream.ToArray()
    if ($id -cne $config.rootfs.diff_ids[$i]) { throw 'Layer mismatch' }
    if ($i -lt $base.Count) {
        if ($id -cne "sha256:$($base[$i])") { throw 'Unexpected runtime layer' }
        $stream.Dispose()
        continue
    }
    # Проверяем каждый слой приложения отдельно, включая перекрытые файлы.
    $stream.Position = 0
    $layer = [TarReader]::new($stream)
    try {
        while ($file = $layer.GetNextEntry()) {
            $name = $file.Name.TrimEnd('/')
            if ($Role -eq 'migrator' -and $file.EntryType -eq 'Directory' -and $name -ceq 'app/Seed') { continue }
            if ($file.EntryType -eq 'Directory' -and $name -cin 'app','app/wwwroot','data','archive','usr','usr/local','usr/local/bin','home','home/app','home/app/.codex') { continue }
            if ($file.EntryType -notin 'RegularFile','V7RegularFile' -or $name -cnotin $allowed) {
                throw "Unexpected application file $name"
            }
            $data = Read-Entry $file
            $seen.Add($name,$true)
            if ($name -eq 'usr/local/bin/codex-code-mode-host') {
                if ((Get-Digest $data) -cne 'sha256:f49bd4f0c0cc73cf1ec3a719009e07ce5b6e100520d023c760cc203fb37e5c6f') { throw 'Code mode host digest mismatch' }
                continue
            }
            if ($name -eq 'usr/local/bin/codex') {
                if ((Get-Digest $data) -cne 'sha256:b76a027d6b210f9a8da7aaf321dd235c700f0ef7a794d4a5314b9af6c134f0f0') { throw 'Codex digest mismatch' }
                continue
            }
            if ($name -eq 'app/appsettings.json' -and (Get-Digest $data) -ne (Get-Digest ([File]::ReadAllBytes((Join-Path $Context 'src/Simulator.Hosting/appsettings.json'))))) { throw 'Settings mismatch' }
            if ($name -eq 'app/bundle.json' -and (Get-Digest $data) -ne (Get-Digest ([File]::ReadAllBytes((Join-Path $Context 'bundle.json'))))) { throw 'Instruction mismatch' }
            Assert-PublicText ([Text.Encoding]::UTF8.GetString($data))
            Assert-PublicText ([Text.Encoding]::Unicode.GetString($data))
            if ($name.StartsWith('app/Seed/')) {
                $source = Join-Path $Context ('src/Simulator.Migrator/' + $name.Substring(4))
                if ((Get-Digest $data) -ne (Get-Digest ([File]::ReadAllBytes($source)))) { throw 'Seed mismatch' }
            }
            if ($name.StartsWith('app/wwwroot/')) {
                $source = Join-Path $Context ('src/Simulator.WebApi/' + $name.Substring(4))
                if ((Get-Digest $data) -ne (Get-Digest ([File]::ReadAllBytes($source)))) { throw 'Asset mismatch' }
            }
        }
    } finally { $layer.Dispose() }
}
foreach ($path in $allowed) {
    if (!$seen.ContainsKey($path)) { throw "Incomplete application: $path" }
}
Write-Host 'OCI layers, metadata and assets verified'
[pscustomobject]@{ Manifest=$manifestDigest; Config=$manifest.config.digest; Archive=(Get-FileHash $Archive).Hash }
