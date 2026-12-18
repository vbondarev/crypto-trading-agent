$ErrorActionPreference = 'Stop'
$root = [IO.Directory]::CreateTempSubdirectory('ci-tests-').FullName
try {
    $assembly = "$root/sample.dll"
    Set-Content $assembly 'sample'
    $hash = (Get-FileHash $assembly).Hash
    $catalog = Get-Content -Raw "$PSScriptRoot/cases.json" | ConvertFrom-Json
    $now = [DateTimeOffset]::UtcNow
    $legacyNames = foreach ($id in $catalog.archive + $catalog.manual) {
        $id -creplace '^Simulator\.Core\.Tests\.\w+\.', 'Simulator.Core.Tests.'
    }
    # Независимый эталон миграции. Дерево исходников читают только тесты.
    $testRoot = Get-Item "$PSScriptRoot/../../tests/Simulator.Core.Tests"
    $files = Get-ChildItem $testRoot -Recurse -File -Filter '*.cs'
    $names = foreach ($name in $legacyNames) {
        $className = $name.Split('.')[3]
        $source = @($files | Where-Object Name -CEQ "$className.cs")
        if ($source.Count -ne 1 -or !(Select-String -LiteralPath $source[0] -Pattern "\bclass $className\b" -CaseSensitive -Quiet)) {
            throw "Ambiguous class $className"
        }
        $folder = [IO.Path]::GetRelativePath($testRoot.FullName, $source[0].DirectoryName).Replace([IO.Path]::DirectorySeparatorChar, [char]'.')
        $name.Replace(".$className.", ".$folder.$className.")
    }
    if ([string]::Join(';', $names) -cne [string]::Join(';', ($catalog.archive + $catalog.manual))) { throw 'Catalog paths' }
    function New-Rows($names) {
        foreach ($name in $names) {
            $method, $variant = $name.Split('|')
            $type, $member = $method -split '\.(?=[^.]+$)'
            $label = if ($variant) { $method + '(id: &quot;' + $variant + '&quot;)' } else { $method }
            '<test name="{0}" type="{1}" method="{2}" result="Skip"/>' -f $label,$type,$member
        }
    }
    $rows = New-Rows $names
    $legacyRows = New-Rows $legacyNames
    $xml = '<assemblies><assembly name="{0}" failed="0" errors="0" not-run="0" passed="1" skipped="44" total="45" start-rtf="{1}"><test result="Pass"/>{2}</assembly></assemblies>' -f $assembly,$now.ToString('o'),($rows -join '')
    function Test-Report($Text, $Expected, $Digest = $hash, $Reason = '') {
        Set-Content "$root/ordinary.xml" $Text
        $passed = $true
        try { & "$PSScriptRoot/verify.ps1" ordinary $root $assembly $Digest ($now.ToUnixTimeSeconds()) }
        catch {
            if ($Reason -and $_.Exception.Message -cne $Reason) { throw }
            $passed = $false
        }
        if ($passed -ne $Expected) { throw 'Incorrect report verdict' }
    }
    Test-Report $xml $true
    # Старый каталог целиком должен отклоняться даже при правильных счётчиках.
    Test-Report ($xml.Replace(($rows -join ''), ($legacyRows -join ''))) $false -Reason 'Unexpected cases'
    Test-Report ($xml.Replace($rows[43], $legacyRows[43])) $false
    Test-Report ($xml.Replace('xrp-long','wrong')) $false
    Test-Report ($xml.Replace('ArchivedAdaWindow','Other')) $false
    Test-Report ($xml.Replace($rows[0],'').Replace('skipped="44" total="45"','skipped="43" total="44"')) $false
    Test-Report $xml $false 'wrong'
    Test-Report ($xml.Replace($rows[0],$rows[1])) $false
    Test-Report ($xml.Replace($rows[0],'')) $false
    Test-Report ($xml.Replace('TimingTests','OtherTests')) $false
    Test-Report ($xml.Replace('Pass','Fail')) $false
    Test-Report ($xml.Replace($now.ToString('o'),$now.AddMinutes(-1).ToString('o'))) $false
    Test-Report ('<!DOCTYPE assemblies>' + $xml) $false
    Test-Report '<assemblies/>' $false
    Set-Content "$root/old.xml" $xml
    Test-Report $xml $false
    $archive = "$root/sample"
    $run = New-Item -ItemType Directory -Path "$archive/reports/archive-$([guid]::NewGuid().ToString('N'))" -Force
    $report = "$((Get-ChildItem -LiteralPath "$archive/reports").FullName)/archive-results.xml"
    $items = @(foreach ($name in $names[0..31]) {
        $method, $variant = $name.Split('|')
        @{test=$method;variant=$variant;result='Pass'}
    })
    $receipt = @{
        assembly_sha256=$hash.ToLowerInvariant()
        report=$report
        archive_profile=@{total=32;passed=32;failed=0;skipped=0;not_run=0;results=$items}
        results=$items
    }
    $strict = $xml.Replace('passed="1" skipped="44" total="45"', 'passed="32" skipped="0" total="32"')
    $strict = $strict.Replace('<test result="Pass"/>','').Replace(($rows -join ''),($rows[0..31] -join '')).Replace('Skip','Pass')
    function Test-ArchiveReport($Reason) {
        $receipt | ConvertTo-Json -Depth 6 | Set-Content "$run/archive-acceptance.json"
        $errorText = ''
        try { & "$PSScriptRoot/verify.ps1" archive $archive $assembly ($hash.ToLowerInvariant()) ($now.ToUnixTimeSeconds()) }
        catch { $errorText = $_.Exception.Message }
        if ($errorText -cne $Reason) { throw "Expected $Reason, got $errorText" }
    }
    Set-Content $report $strict
    # Корректный синтетический отчёт должен дойти до отдельной проверки описи.
    Test-ArchiveReport 'Missing inventory'
    $receipt.report = "$root/previous/archive-results.xml"
    Test-ArchiveReport 'Receipt'
    $receipt.report = $report
    Set-Content $report ($strict.Replace($now.ToString('o'),$now.AddMinutes(-1).ToString('o')))
    Test-ArchiveReport 'Stale report'
    Set-Content $report ($strict.Replace($rows[0].Replace('Skip','Pass'),$rows[1].Replace('Skip','Pass')))
    Test-ArchiveReport 'Duplicate'
    Set-Content $report $strict
    $receipt.results = @($items[1]) + $items[1..31]
    Test-ArchiveReport 'Duplicate'
    $receipt.results = $items
    $legacyItems = @(foreach ($name in $legacyNames[0..31]) {
        $method, $variant = $name.Split('|')
        @{test=$method;variant=$variant;result='Pass'}
    })
    $receipt.results = $legacyItems
    Test-ArchiveReport 'Receipt cases'
    $receipt.results = $items
    $receipt.archive_profile.results = $legacyItems
    Test-ArchiveReport 'Receipt cases'
    $receipt.archive_profile.results = $items
    $receipt.results = $items[1..31]
    Test-ArchiveReport 'Receipt cases'
    $receipt.results = $items
    foreach ($bad in @(
        $strict.Replace('xrp-long','wrong')
        $strict.Replace('ArchivedAdaWindow','Other')
        $strict.Replace($rows[0].Replace('Skip','Pass'),$legacyRows[0].Replace('Skip','Pass'))
        $strict.Replace($rows[0].Replace('Skip','Pass'),'').Replace('passed="32" skipped="0" total="32"','passed="31" skipped="0" total="31"')
    )) {
        Set-Content $report $bad
        Test-ArchiveReport 'Unexpected cases'
    }
    # Все три источника согласованы по старым именам. Их должен отклонить сам каталог.
    $legacyXml = $strict.Replace(($rows[0..31] -join '').Replace('Skip','Pass'), ($legacyRows[0..31] -join '').Replace('Skip','Pass'))
    Set-Content $report $legacyXml
    $receipt.results = $legacyItems
    $receipt.archive_profile.results = $legacyItems
    Test-ArchiveReport 'Unexpected cases'
    Write-Output 'Rejected both complete legacy profiles'
    Set-Content "$run/extra.xml" $strict
    Test-ArchiveReport 'XML count'
    Write-Output 'Report contracts passed'
} finally {
    if ([IO.Path]::GetDirectoryName($root) -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and
        [IO.Path]::GetFileName($root).StartsWith('ci-tests-')) {
        Remove-Item -LiteralPath $root -Recurse -Force
    }
}
