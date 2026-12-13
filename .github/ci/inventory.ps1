param([string]$Head)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$tree = git -c core.quotepath=false ls-tree -r --name-only $Head
if ($tree -match '^"|[|]') { throw 'Ambiguous path' }
$paths = [string[]]@($tree | Where-Object { $_ -match '\.[^/]*proj$' })
[Array]::Sort($paths, [StringComparer]::Ordinal)
[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes(($paths -join "|"))))
