param([Parameter(Mandatory)][string]$Helper)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$testRoot = [IO.Directory]::CreateTempSubdirectory('role-test-')
$source = Join-Path $testRoot.FullName 'synthetic.json'
$pair = @{Application=@{Username='test_app';Password='app-marker'};Migrations=@{Username='test_owner';Password='owner-marker'}}
function Test-Projection([string]$Json, [bool]$Accept) {
    $output = $testRoot.CreateSubdirectory([guid]::NewGuid().ToString('N'))
    try {
        [IO.File]::WriteAllText($source,$Json)
        $log = dotnet $Helper $source $output.FullName 2>&1
        if (($LASTEXITCODE -eq 0) -ne $Accept -or "$log" -match 'marker') { throw 'Unexpected exit or exposure' }
        if (!$Accept) {
            if ($output.GetFiles().Count -ne 0) { throw 'Unexpected stale output' }
            return
        }
        $inputData = $Json | ConvertFrom-Json
        $app = Get-Content -Raw (Join-Path $output.FullName 'app') | ConvertFrom-Json
        $owner = Get-Content -Raw (Join-Path $output.FullName 'owner') | ConvertFrom-Json
        $web = Get-Content -Raw (Join-Path $output.FullName 'web') | ConvertFrom-Json
        if ($app.Password -cne $inputData.Application.Password -or $owner.Password -cne $inputData.Migrations.Password -or
            $web.Password -cne $app.Password -or $web.Bls -cne $inputData.Bls -or $web.Fred -cne $inputData.Fred -or
            $app.PSObject.Properties.Name.Count -ne 2 -or $owner.PSObject.Properties.Name.Count -ne 2 -or
            $web.PSObject.Properties.Name -contains 'Migrations') { throw 'Wrong projection' }
    } finally {
        foreach ($name in 'app','owner','web') { [IO.File]::Delete((Join-Path $output.FullName $name)) }
        $output.Delete()
    }
}
try {
    Test-Projection ($pair | ConvertTo-Json) $true
    $pair.Bls = 'bls-marker'
    Test-Projection ($pair | ConvertTo-Json) $true
    $pair.Fred = 'fred-marker'
    Test-Projection ($pair | ConvertTo-Json) $true
    $pair.Fred = 'replacement-marker'
    Test-Projection ($pair | ConvertTo-Json) $true
    $pair.Remove('Bls')
    Test-Projection ($pair | ConvertTo-Json) $true
    $json = $pair | ConvertTo-Json -Compress
    Test-Projection ('{"Fred":"duplicate-marker",'+$json.Substring(1)) $false
    Test-Projection ('{"Other":"extra-marker",'+$json.Substring(1)) $false
    Test-Projection $json.Substring(1) $false
    $pair.Application.Remove('Password')
    Test-Projection ($pair | ConvertTo-Json) $false
    'Role projections: 9 cases passed'
} finally {
    [IO.File]::Delete($source)
    $testRoot.Delete()
}
