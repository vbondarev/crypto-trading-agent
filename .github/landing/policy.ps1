$staticFiles = 'index.html','site.css','demo.js','research.js'
$seedFiles = @(foreach ($entry in git ls-files --stage -- 'src/Simulator.Migrator/Seed/') {
    if ($entry -cnotmatch '^100644 [0-9a-f]+ 0\tsrc/Simulator\.Migrator/(Seed/[a-z][a-z0-9_]*\.json)\z') {
        throw 'Unexpected seed path or file type'
    }
    $Matches[1]
})
if ($LASTEXITCODE -or !$seedFiles) { throw 'Missing tracked seed files' }
foreach ($file in Get-ChildItem -LiteralPath 'src/Simulator.Migrator/Seed' -Force -ErrorAction Stop) {
    if ($file.PSIsContainer -or $file.LinkType -or "Seed/$($file.Name)" -cnotin $seedFiles) {
        throw 'Unexpected or linked seed file'
    }
}
$buildProjects = @(
    'Simulator.WebApi', 'Simulator.Coordinator', 'Simulator.Hosting'
    'Simulator.Contracts', 'Simulator.DatabaseHosting', 'Simulator.Importer'
    'Simulator.Migrator', 'Simulator.Application', 'Simulator.Core'
)

# Git pathspecs match nested source directories as well as the project root.
$sourcePatterns = foreach ($buildProject in $buildProjects) {
    "src/$buildProject/*.cs"
    "src/$buildProject/*.csproj"
}
$buildSources = git -c core.quotePath=false ls-files -- @sourcePatterns
if ($LASTEXITCODE -or !$buildSources) { throw 'Cannot enumerate tracked build sources' }

$inputsForBuild = @(
    foreach ($sourcePath in $buildSources) {
        if ($sourcePath -match '/(bin|obj)/') { continue }
        $sourcePath
    }

    # Configuration and resources are explicitly allowed, never collected by extension across src.
    'global.json','Directory.Build.props','Directory.Packages.props','.editorconfig'
    'src/Simulator.WebApi/Codex.Dockerfile'
    'src/Simulator.WebApi/Dockerfile'
    'src/Simulator.Hosting/appsettings.json'
    foreach ($file in $seedFiles) { "src/Simulator.Migrator/$file" }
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
