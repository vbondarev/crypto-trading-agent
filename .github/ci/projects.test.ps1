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
function Test-Inventory($Expected, $Job=$test, [string[]]$AdditionalJobs=@()) {
    $paths = [string[]]@(Get-ChildItem $root -File -Recurse -Filter *.csproj | ForEach-Object { [IO.Path]::GetRelativePath($root,$_.FullName).Replace('\','/') })
    [Array]::Sort($paths,[StringComparer]::Ordinal)
    $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes(($paths -join "|"))))
    $ok = $false
    try {
        & "$PSScriptRoot/projects.ps1" $root $Job $hash $AdditionalJobs
        $ok = $true
    } catch { if ($Expected) { throw } }
    if ($ok -ne $Expected) { throw 'Unexpected inventory verdict' }
}
try {
    Write-Fixture 'Directory.Build.props' '<Project><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>'
    foreach ($name in 'Analytics','Simulator.Core') {
        Write-Fixture "src/$name/$name.csproj" $library
    }
    Write-Fixture $test $tests
    Test-Inventory $false 'missing'
    $application = 'src/Simulator.Application/Simulator.Application.csproj'
    $obsolete = 'src/Simulator.Web/Simulator.Web.csproj'
    $api = 'src/Simulator.WebApi/Simulator.WebApi.csproj'
    Write-Fixture $application $library
    Test-Inventory $false
    Remove-Item -LiteralPath (Join-Path $root $application)
    Write-Fixture $api '<Project Sdk="Microsoft.NET.Sdk.Web" />'
    Test-Inventory $false
    Write-Fixture $obsolete $library
    Test-Inventory $false
    Write-Fixture $application $library
    Test-Inventory $false
    Remove-Item -LiteralPath (Join-Path $root $obsolete)
    $layout = & "$PSScriptRoot/layout.ps1" -Paths @($application,$api)
    if ($layout.Library -cne 'Simulator.Application' -or $layout.HostProject -cne 'Simulator.WebApi') { throw 'Incorrect project roles' }
    Test-Inventory $true
    Write-Fixture 'src/Simulator.Coordinator/Simulator.Coordinator.csproj' '<Project Sdk="Microsoft.NET.Sdk.Web" />'
    Test-Inventory $false
    foreach ($name in 'Migrator','Importer') {
        Write-Fixture "src/Simulator.$name/Simulator.$name.csproj" '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType></PropertyGroup></Project>'
    }
    Test-Inventory $true
    Write-Fixture 'src/Данные/Данные.csproj' $library
    Push-Location $root
    try {
        git init -q
        git add .
        $hash = & "$PSScriptRoot/inventory.ps1" (git write-tree)
        & "$PSScriptRoot/projects.ps1" $root $test $hash
    } finally { Pop-Location }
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
    Write-Fixture 'A/Directory.Build.targets' '<Project><PropertyGroup><TargetFrameworks>net10.0;net11.0</TargetFrameworks></PropertyGroup></Project>'
    Test-Inventory $false
    Write-Fixture 'A/Directory.Build.targets' '<Project />'
    Write-Fixture 'A/A.csproj' '<Project Sdk="Microsoft.NET.Sdk"><ItemGroup><PackageReference Include="xunit" Version="2.9.3" /></ItemGroup></Project>'
    Test-Inventory $false
    # Имитируем подключение второго тестового проекта. Доверенное задание должно запустить его тест и включить результат в отчёт.
    $added = 'A/A.csproj'
    Write-Fixture $added '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><OutputType>Exe</OutputType><IsTestProject>true</IsTestProject></PropertyGroup><ItemGroup><PackageReference Include="xunit.v3.mtp-v2" Version="4.0.4" /></ItemGroup></Project>'
    Write-Fixture 'A/Example.cs' 'public class Coverage { [Xunit.Fact] public void Connected() { Xunit.Assert.True(true); } }'
    Test-Inventory $false
    Test-Inventory $true $test @($added)
    $PSNativeCommandUseErrorActionPreference = $true
    dotnet test --project (Join-Path $root $added) -c Release -- --report-xunit-xml --results-directory $root --report-xunit-xml-filename proof.xml
    $report = [xml](Get-Content -Raw -LiteralPath (Join-Path $root 'proof.xml'))
    if ($report.SelectNodes("//test[@type='Coverage' and @method='Connected' and @result='Pass']").Count -ne 1) {
        throw 'Missing test execution'
    }
    Write-Output 'Project coverage passed'
} finally {
    Remove-Item -LiteralPath $root -Recurse -Force
}
