param($Mode, $Out, $Dll, $Hash, [long]$Start, [switch]$Fingerprint)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
function Get-IdentitySet($Actual) {
    $ids = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($item in $Actual) {
        if (!$ids.Add($item)) { throw 'Duplicate' }
    }
    return ,$ids
}
function Assert-Profile($Expected, $Actual) {
    # Both inputs to the migration are pinned in BASE, never inferred from the report.
    $next = foreach ($id in $Expected) {
        if ($id -cnotmatch '^Simulator\.Core\.Tests\.(\w+)\.(\w+\|[^|]*)$') { throw 'Catalog' }
        $className = $Matches[1]
        $suffix = $Matches[2]
        $folder = $folders[$className]
        if (!$folder -or $folder -cnotmatch '^[A-Za-z]+$') { throw 'Folder' }
        "Simulator.Core.Tests.$folder.$className.$suffix"
    }
    $oldSet = Get-IdentitySet $Expected
    $newSet = Get-IdentitySet $next
    $actualSet = Get-IdentitySet $Actual
    if (!$oldSet.SetEquals($actualSet) -and !$newSet.SetEquals($actualSet)) { throw 'Unexpected cases' }
}
function Assert-ReceiptCases($Results, $Expected) {
    $ids = foreach ($row in $Results) {
        if ($row.result -cne 'Pass' -or $row.test -isnot [string] -or
            ($null -ne $row.variant -and $row.variant -isnot [string])) { throw 'Incomplete' }
        "$($row.test)|$($row.variant)"
    }
    if (!(Get-IdentitySet $ids).SetEquals([string[]]$Expected)) { throw 'Receipt cases' }
}
$catalog = Get-Content -Raw "$PSScriptRoot/cases.json" | ConvertFrom-Json
$folders = Get-Content -Raw "$PSScriptRoot/case-folders.json" | ConvertFrom-Json -AsHashtable
if ($catalog.archive.Count -ne 32 -or $catalog.manual.Count -ne 12) { throw 'Catalog' }
if ((Get-FileHash -LiteralPath $Dll).Hash -ne $Hash) { throw 'Assembly changed' }
$root = Get-Item -LiteralPath $Out -Force
$items = @(Get-ChildItem -LiteralPath $Out -Recurse -Force)
if ($root.LinkType -or @($items | Where-Object LinkType).Count) { throw 'Link' }
if ($Mode -eq 'archive') {
    $runs = @(Get-ChildItem -LiteralPath "$Out/reports" -Force)
    if ($runs.Count -ne 1 -or $runs[0].Name -cnotmatch '^archive-[a-f0-9]{32}$') { throw 'Run' }
    $dir = $runs[0].FullName
    $path = "$dir/archive-results.xml"
    $receipt = Get-Content -Raw -LiteralPath "$dir/archive-acceptance.json" | ConvertFrom-Json
    $summary = $receipt.archive_profile
    if ($receipt.report -cne $path -or $receipt.assembly_sha256 -cne $Hash -or
        $summary.total -ne 32 -or $summary.passed -ne 32 -or $summary.failed -or $summary.skipped -or $summary.not_run) { throw 'Receipt' }
}
elseif ($Mode -eq 'ordinary') {
    $path = "$Out/ordinary.xml"
} else { throw 'Profile' }

function Assert-Inventory {
    $registry = "$Out/profile/registry.json"
    if (!(Test-Path -LiteralPath $registry)) { throw 'Missing inventory' }
    if ((Get-FileHash $registry).Hash -ne '2501861DEBB018338CCCFF8226CB4BC3696E2580D20132FE6E982D876A2EEA33') { throw 'Registry' }
    $inventory = (Get-Content -Raw $registry | ConvertFrom-Json -AsHashtable).files
    if ($inventory.Count -ne 3412 -or @(Get-ChildItem "$Out/profile" -Force -File -Recurse).Count -ne 3414) { throw 'Inventory' }
    foreach ($entry in $inventory.GetEnumerator()) {
        if ((Get-FileHash -LiteralPath "$Out/profile/$($entry.Key)").Hash -ne $entry.Value.sha256) { throw 'Data' }
    }
}
if (@($items | Where-Object Extension -eq '.xml').Count -ne 1) { throw 'XML count' }
$settings = [System.Xml.XmlReaderSettings]::new()
$settings.DtdProcessing = 'Prohibit'
$settings.MaxCharactersInDocument = 33554432
$reader = [System.Xml.XmlReader]::Create($path, $settings)
$doc = [xml]::new()
try { $doc.Load($reader) } finally { $reader.Dispose() }
$modules = $doc.SelectNodes('/assemblies/assembly')
if ($modules.Count -ne 1) { throw 'Module count' }
$module = $modules[0]
$started = [DateTimeOffset]::Parse($module.'start-rtf')
if ($Start -le 0 -or $started.ToUnixTimeSeconds() -lt $Start -or
    $started -gt [DateTimeOffset]::UtcNow) { throw 'Stale report' }
$tests = $module.SelectNodes('.//test')
if ($module.name -cne $Dll -or $module.failed -ne '0' -or $module.errors -ne '0' -or
    $module.'not-run' -ne '0' -or $tests.Count -ne [int]$module.total) { throw 'Invalid result' }
$passed = 0
$ids = @(foreach ($test in $tests) {
    if ($test.result -ceq 'Pass') {
        $passed++
        if ($Mode -eq 'ordinary') { continue }
    } elseif ($test.result -cne 'Skip' -or $Mode -eq 'archive') { throw 'Test failure' }
    $method = "$($test.type).$($test.method)"
    $variant = ''
    if ($test.name -cne $method) {
        if (!$test.name.StartsWith("$method(", [StringComparison]::Ordinal) -or
            $test.name.Substring($method.Length) -cnotmatch '^\((?:id|label|name): "([^"]+)"[),]') { throw 'Identity' }
        $variant = $Matches[1]
    }
    "$method|$variant"
})
if ($passed -lt 1 -or $passed -ne [int]$module.passed -or $tests.Count - $passed -ne [int]$module.skipped) { throw 'Counters' }
if ($Mode -eq 'archive') {
    Assert-Profile $catalog.archive $ids
    Assert-ReceiptCases $receipt.results $ids
    Assert-ReceiptCases $summary.results $ids
    Assert-Inventory
}
else { Assert-Profile ($catalog.archive + $catalog.manual) $ids }
# Local only. Never copy individual test names or reports out of the volume.
if ($Fingerprint -and $Mode -eq 'ordinary') {
    $rows = [string[]]@(foreach ($case in $tests) {
        ConvertTo-Json -Compress -InputObject @($case.type,$case.method,$case.name,$case.result)
    })
    [Array]::Sort($rows,[StringComparer]::Ordinal)
    $bytes = [Text.Encoding]::UTF8.GetBytes(($rows -join [char]10))
    Write-Output ("{0}:{1}" -f $rows.Length, [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)))
}
