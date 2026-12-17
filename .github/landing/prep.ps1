param([Parameter(Mandatory)][string]$Context)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/policy.ps1"

# Never send the checkout, .git, local reports, bin or obj to the builder.
if (Test-Path -LiteralPath $Context) { throw 'Expected a new build context' }
foreach ($path in $inputsForBuild) {
    $source = Get-Item -Force -LiteralPath $path
    for ($item = $source; $item; $item = $item.PSIsContainer ? $item.Parent : $item.Directory) {
        if ($item.LinkType) { throw 'Linked input' }
    }
    $content = [IO.File]::ReadAllText($source.FullName)
    Assert-PublicText $content
    if ($path -like '*/wwwroot/*' -and $content -match '(?<!\w)\d{9,}(?!\w)|https?://|<script[^>]+application/json') {
        throw 'Unexpected external resource or embedded snapshot'
    }
    $dest = Join-Path $Context $path
    New-Item -ItemType Directory -Force (Split-Path $dest) | Out-Null
    Copy-Item -LiteralPath $path -Destination $dest
}
Write-Host 'Landing context checked'
node .github/docs-ci/bundle.mjs (Join-Path $Context 'bundle.json')
if ($LASTEXITCODE) { throw 'Invalid instruction bundle' }
