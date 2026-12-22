param([string]$Root, [string]$TestProject, [string]$InventoryHash, [string[]]$AdditionalJobs = @())
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
# Запускаем только в одноразовом изолированном контейнере до восстановления пакетов, способного изменить исходники.
$known = @(
    'src/Analytics/Analytics.csproj'
    'src/Simulator.Core/Simulator.Core.csproj'
    'tests/Simulator.Core.Tests/Simulator.Core.Tests.csproj'
)
if ($TestProject -cne $known[-1]) { throw 'Missing test job' }
$paths = [string[]]@(Get-ChildItem -LiteralPath $Root -File -Force -Recurse | Where-Object Extension -Match 'proj$' |
    ForEach-Object { [IO.Path]::GetRelativePath($Root, $_.FullName).Replace('\','/') })
[Array]::Sort($paths, [StringComparer]::Ordinal)
$actual = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes(($paths -join "|"))))
if ($actual -cne $InventoryHash) { throw 'Source inventory mismatch' }
$layout = & "$PSScriptRoot/layout.ps1" -Paths $paths
foreach ($name in $layout.Library, $layout.HostProject) {
    $known += "src/$name/$name.csproj"
}
# Контроллер из BASE должен принимать как прежнюю структуру, так и полный комплект S03.
$apps = @('Coordinator','Migrator','Importer' | ForEach-Object { "src/Simulator.$_/Simulator.$_.csproj" })
if ($paths | Where-Object { $_ -cin $apps }) { $known += $apps }
foreach ($path in ($known + $AdditionalJobs)) {
    if ($paths -cnotcontains $path) { throw 'Missing project' }
}
foreach ($path in $paths) {
    if ($path -cnotmatch '\.(cs|fs|vb)proj$') { throw 'Unsupported project' }
    $file = Join-Path $Root $path
    $xml = [xml](Get-Content -Raw -LiteralPath $file)
    $info = dotnet msbuild $file -nologo -p:Configuration=Release -getProperty:TargetFrameworks,TargetFramework,IsTestProject,OutputType,IsTestingPlatformApplication -getItem:PackageReference | ConvertFrom-Json
    if ($info.Properties.TargetFrameworks -or !$info.Properties.TargetFramework -or !$info.Properties.OutputType) { throw 'Missing evaluation' }
    if ($path -ceq $TestProject -or $path -cin $AdditionalJobs) {
        if ($info.Properties.IsTestProject -ne 'true') { throw 'Test role lost' }
        continue
    }
    $packages = @($info.Items.PackageReference | ForEach-Object { $_.Identity })
    $framework = '(^|[./\\_-])(xunit|nunit|mstest|tunit|testhost|testplatform|testing|tests?|testsdk)([./\\_-]|$)'
    if ($path -match $framework -or $xml.Project.Sdk -match $framework -or
        $xml.SelectNodes("//*[local-name()='IsTestProject' and normalize-space(.)!='false'] | //Target[contains(@Name,'VSTest')]").Count -or
        ($packages -match $framework) -or $info.Properties.IsTestProject -notin @('', 'false') -or
        $info.Properties.IsTestingPlatformApplication -notin @('', 'false')) { throw 'Uncovered tests' }
    if ($path -cnotin $known -and ($xml.Project.Sdk -cne 'Microsoft.NET.Sdk' -or
        $info.Properties.OutputType -ne 'Library')) { throw 'Unclassified project' }
}
