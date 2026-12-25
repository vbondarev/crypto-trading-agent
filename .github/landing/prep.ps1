param([Parameter(Mandatory)][string]$Context, [switch]$PostgresTests)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/policy.ps1" -SyntheticContext:$PostgresTests

# Рабочую копию, .git, локальные отчёты, bin и obj не передаём сборщику.
if (Test-Path -LiteralPath $Context) { throw 'Expected a new build context' }
if (!$PostgresTests) {
    # Не упаковывать локальную проекцию, оставленную владельцу для ревью.
    git diff --quiet HEAD -- src/Simulator.Migrator/Seed
    if ($LASTEXITCODE) { throw 'Only the reviewed, committed seed can be packaged' }
}
foreach ($path in $inputsForBuild) {
    $source = Get-Item -Force -LiteralPath $path
    for ($item = $source; $item; $item = $item.PSIsContainer ? $item.Parent : $item.Directory) {
        if ($item.LinkType) { throw 'Linked input' }
    }
    $content = [IO.File]::ReadAllText($source.FullName)
    # Тестовые исходники могут содержать имитации секретов для отрицательных сценариев.
    if (!$PostgresTests -or $path -cnotin $testInputs) { Assert-PublicText $content }
    if ($path -like '*/wwwroot/*' -and $content -match '(?<!\w)\d{9,}(?!\w)|https?://|<script[^>]+application/json') {
        throw 'Unexpected external resource or embedded snapshot'
    }
    $dest = Join-Path $Context $path
    New-Item -ItemType Directory -Force (Split-Path $dest) | Out-Null
    Copy-Item -LiteralPath $path -Destination $dest
}
Write-Host 'Landing context checked'
if ($PostgresTests) { return }
node .github/docs-ci/bundle.mjs (Join-Path $Context 'bundle.json')
if ($LASTEXITCODE) { throw 'Invalid instruction bundle' }
