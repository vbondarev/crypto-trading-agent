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
    Write-Output 'Report contracts passed'
} finally {
    if ([IO.Path]::GetDirectoryName($root) -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and
        [IO.Path]::GetFileName($root).StartsWith('ci-tests-')) {
        Remove-Item -LiteralPath $root -Recurse -Force
    }
}
