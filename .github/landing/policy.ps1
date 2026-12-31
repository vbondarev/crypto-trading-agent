param([switch]$SyntheticContext)
$staticFiles = 'index.html','site.css','demo.js','research.js','search.js'
$seedFiles = @(foreach ($entry in git ls-files --stage -- 'src/Simulator.Migrator/Seed/') {
    if ($entry -cnotmatch '^100644 [0-9a-f]+ 0\tsrc/Simulator\.Migrator/(Seed/[a-z][a-z0-9_]*\.json)\z') {
        throw 'Unexpected seed path or file type'
    }
    $Matches[1]
})
if ($LASTEXITCODE -or !$seedFiles) { throw 'Missing tracked seed files' }
if (!$SyntheticContext) {
    foreach ($file in Get-ChildItem -LiteralPath 'src/Simulator.Migrator/Seed' -Force -ErrorAction Stop) {
        if ($file.PSIsContainer -or $file.LinkType -or "Seed/$($file.Name)" -cnotin $seedFiles) {
            throw 'Unexpected or linked seed file'
        }
    }
}
$buildProjects = @(
    'Simulator.WebApi', 'Simulator.Coordinator', 'Simulator.Hosting'
    'Simulator.Contracts', 'Simulator.DatabaseHosting', 'Simulator.Importer'
    'Simulator.Migrator', 'Simulator.Application', 'Simulator.Persistence', 'Simulator.Core'
)

# On Linux pwsh expands wildcard arguments before Git sees them, dropping nested files.
$sourceDirectories = foreach ($buildProject in $buildProjects) { "src/$buildProject/" }
$buildSources = git -c core.quotePath=false ls-files -- @sourceDirectories
if ($LASTEXITCODE -or !$buildSources) { throw 'Cannot enumerate tracked build sources' }

$testInputs = @()
if ($SyntheticContext) {
    $testInputs = @('tests/Simulator.Core.Tests/Simulator.Core.Tests.csproj')
    $testSources = git -c core.quotePath=false ls-files --stage -- 'tests/Simulator.Postgres.Tests/'
    if ($LASTEXITCODE -or !$testSources) { throw 'Missing PostgreSQL test sources' }
    foreach ($entry in $testSources) {
        if ($entry -cnotmatch '^100644 [0-9a-f]+ 0\t(tests/Simulator\.Postgres\.Tests/[A-Za-z0-9_.]+\.cs)\z') {
            throw 'Unexpected PostgreSQL test input'
        }
        $testInputs += $Matches[1]
    }
}

$inputsForBuild = @(
    foreach ($sourcePath in $buildSources) {
        if ($sourcePath -cnotmatch '\.(cs|csproj)\z' -or $sourcePath -match '/(bin|obj)/') { continue }
        $sourcePath
    }

    # Configuration and resources are explicitly allowed, never collected by extension across src.
    'global.json','Directory.Build.props','Directory.Packages.props','.editorconfig'
    'src/Simulator.WebApi/Codex.Dockerfile'
    'src/Simulator.WebApi/Dockerfile'
    if (!$SyntheticContext) {
        'src/Simulator.Hosting/appsettings.json'
        foreach ($file in $seedFiles) { "src/Simulator.Migrator/$file" }
    }
    $testInputs
    foreach ($asset in $staticFiles) { "src/Simulator.WebApi/wwwroot/$asset" }
)

function Assert-PublicText([string]$Text) {
    if ($Text -match 'LANDING_PRIVATE_SENTINEL|veles\.finance|/cabinet/|(?i:backtest[_-]?id|report[_-]?id|api[_-]?key|access[_-]?token|password|client_secret)\s*["'']?\s*[:=]|gh[pousr]_[A-Za-z0-9]{20,}|github_pat_|-----BEGIN [A-Z ]*PRIVATE KEY|SIMULATOR_RESEARCH_ARCHIVE|[A-Za-z]:[\\/]Users[\\/]|references\.tar') {
        throw 'Restricted content'
    }
}

function Test-CacheFailure([string[]]$Log) {
    $failures = $Log -match '(?i)error:|failed to solve:'
    if ($failures -match '(?i)process .+ did not complete successfully|dockerfile parse error|failed to read dockerfile') {
        return $false
    }
    return [bool]($failures -match '(?i)cache (import|export|manifest|backend|service)|gha cache|actions\.githubusercontent\.com|ACTIONS_(CACHE|RUNTIME|RESULTS)|cache\.actions|cache-from|cache-to|cache.*(timeout|unavailable|forbidden|expired|authentication|permission denied)')
}

# BuildKit may echo credentials, URLs and command arguments. Emit only known labels and numeric diagnostics.
function Get-BuildFailureSummary([string[]]$Log) {
    $steps = @{}
    $stage = 'unknown'
    $details = [Collections.Generic.SortedSet[string]]::new([StringComparer]::Ordinal)
    foreach ($line in $Log) {
        if ($line -match '^#(\d+) \[(projects|build|cli|login|service|internal|auth|migrator|migrator-build|importer|importer-build|stage-\d+)(?:\s+(\d+/\d+))?\]') {
            $steps[$Matches[1]] = "$($Matches[2]) $($Matches[3])".Trim()
        } elseif ($line -match '^#(\d+) exporting') {
            $steps[$Matches[1]] = 'export'
        }
        if ($line -match '^#(\d+) ERROR:' -and $steps.ContainsKey($Matches[1])) {
            $stage = $steps[$Matches[1]]
        }
        if ($line -match 'Dockerfile:(\d{1,4})\b') { [void]$details.Add("line=$($Matches[1])") }
        if ($line -match '\berror ((?:CS|NU|MSB|NETSDK)\d{4,5})\b') { [void]$details.Add($Matches[1]) }
        if ($line -match '\bexit code: (\d{1,3})\b') { [void]$details.Add("exit=$($Matches[1])") }
        if ($line -match '\b([45]\d\d) (?:Forbidden|Unauthorized|Not Found|Too Many Requests|Bad Gateway|Internal Server Error|Service Unavailable|Gateway Timeout)\b') {
            [void]$details.Add("HTTP=$($Matches[1])")
        }
        switch -Regex ($line) {
            'no space left' { [void]$details.Add('disk-full') }
            'out of memory|signal: killed' { [void]$details.Add('memory-or-kill') }
            'timeout|deadline exceeded|unexpected EOF|connection reset' { [void]$details.Add('transport') }
            'not found|no such file' { [void]$details.Add('missing') }
            'checksum|digest mismatch|sha256sum: WARNING' { [void]$details.Add('checksum') }
            'failed to (fetch|download|copy)|failed to do request' { [void]$details.Add('transfer') }
            'permission denied|unauthorized' { [void]$details.Add('access') }
            'npm error' { [void]$details.Add('npm') }
            'cache importer|cache manifest|cache key' { [void]$details.Add('cache') }
        }
    }
    "stage=$stage diagnostics=$($details -join ',')"
}
