$staticFiles = 'index.html','site.css','demo.js','research.js'
$inputsForBuild = @(
    'global.json','Directory.Build.props','Directory.Packages.props','.editorconfig'
    'src/Simulator.WebApi/Simulator.WebApi.csproj','src/Simulator.WebApi/Dockerfile','src/Simulator.WebApi/Program.cs'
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
