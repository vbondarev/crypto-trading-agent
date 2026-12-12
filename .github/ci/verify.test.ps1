$ErrorActionPreference = 'Stop'
$root = [IO.Directory]::CreateTempSubdirectory('ci-tests-').FullName
try {
    $assembly = "$root/sample.dll"
    Set-Content $assembly 'sample'
    $hash = (Get-FileHash $assembly).Hash
    $catalog = Get-Content -Raw "$PSScriptRoot/cases.json" | ConvertFrom-Json
    $now = [DateTimeOffset]::UtcNow
    $names = $catalog.archive + $catalog.manual
    $rows = foreach ($name in $names) {
        $method, $variant = $name.Split('|')
        $type, $member = $method -split '\.(?=[^.]+$)'
        $label = if ($variant) { $method + '(id: &quot;' + $variant + '&quot;)' } else { $method }
        '<test name="{0}" type="{1}" method="{2}" result="Skip"/>' -f $label,$type,$member
    }
    $xml = '<assemblies><assembly name="{0}" failed="0" errors="0" not-run="0" passed="1" skipped="44" total="45" start-rtf="{1}"><test result="Pass"/>{2}</assembly></assemblies>' -f $assembly,$now.ToString('o'),($rows -join '')
    function Test-Report($Text, $Expected, $Digest = $hash) {
        Set-Content "$root/ordinary.xml" $Text
        $passed = $true
        try { & "$PSScriptRoot/verify.ps1" ordinary $root $assembly $Digest ($now.ToUnixTimeSeconds()) }
        catch { $passed = $false }
        if ($passed -ne $Expected) { throw 'Incorrect report verdict' }
    }
    Test-Report $xml $true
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
    $items = @(foreach ($name in $catalog.archive) {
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
    # A synthetic valid report must reach the separate inventory gate.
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
    Set-Content "$run/extra.xml" $strict
    Test-ArchiveReport 'XML count'
    Write-Output 'Report contracts passed'
} finally {
    if ([IO.Path]::GetDirectoryName($root) -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and
        [IO.Path]::GetFileName($root).StartsWith('ci-tests-')) {
        Remove-Item -LiteralPath $root -Recurse -Force
    }
}
