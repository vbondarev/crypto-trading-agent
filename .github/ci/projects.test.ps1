$ErrorActionPreference = 'Stop'
$root = (New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid()))).FullName
$test = 'tests/Simulator.Core.Tests/Simulator.Core.Tests.csproj'
$library = '<Project Sdk="Microsoft.NET.Sdk" />'
$tests = '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup></Project>'
function Write-Fixture($Path, $Xml) {
    $file = Join-Path $root $Path
    [void][IO.Directory]::CreateDirectory((Split-Path $file))
    Set-Content -LiteralPath $file -Value $Xml
}
function Test-Inventory($Expected, $Job=$test) {
    $paths = [string[]]@(Get-ChildItem $root -File -Recurse -Filter *.csproj | ForEach-Object { [IO.Path]::GetRelativePath($root,$_.FullName).Replace('\','/') })
    [Array]::Sort($paths,[StringComparer]::Ordinal)
    $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes(($paths -join "|"))))
    $ok = $false
    try {
        & "$PSScriptRoot/projects.ps1" $root $Job $hash
        $ok = $true
    } catch { if ($Expected) { throw } }
    if ($ok -ne $Expected) { throw 'Unexpected inventory verdict' }
}
try {
    Write-Fixture 'Directory.Build.props' '<Project><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>'
    foreach ($name in 'Analytics','Simulator.Core','Simulator.WebApi','Simulator.Web') {
        Write-Fixture "src/$name/$name.csproj" $library
    }
    Write-Fixture $test $tests
    Test-Inventory $false 'missing'
    Write-Fixture 'A/A.csproj' $tests
    Test-Inventory $false
    Write-Fixture 'Simulator.slnx' '<Solution><Project Path="A/A.csproj" /></Solution>'
    Test-Inventory $false
    Write-Fixture 'A/A.csproj' $library
    Test-Inventory $true
    Write-Fixture 'Simulator.slnx' '<Solution />'
    Test-Inventory $true
    Write-Fixture 'A/Directory.Build.targets' '<Project><PropertyGroup><IsTestProject>true</IsTestProject></PropertyGroup></Project>'
    Test-Inventory $false
    Write-Fixture 'A/Directory.Build.targets' '<Project />'
    Write-Fixture 'A/A.csproj' '<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><PackageReference Include="xunit" Version="2.9.3" /></ItemGroup></Project>'
    Test-Inventory $false
    Write-Output 'Project coverage passed'
} finally {
    Remove-Item -LiteralPath $root -Recurse -Force
}
