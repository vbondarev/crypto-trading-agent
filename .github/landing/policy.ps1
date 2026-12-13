$staticFiles = 'index.html','site.css','demo.js','research.js'
$inputsForBuild = @(
    'global.json','Directory.Build.props','Directory.Packages.props','.editorconfig'
    'src/Simulator.Web/Simulator.Web.csproj','src/Simulator.Web/Dockerfile','src/Simulator.Web/Program.cs'
    foreach ($asset in $staticFiles) { "src/Simulator.Web/wwwroot/$asset" }
)

function Assert-PublicText([string]$Text) {
    if ($Text -match 'LANDING_PRIVATE_SENTINEL|veles\.finance|/cabinet/|(?i:backtest[_-]?id|report[_-]?id|api[_-]?key|access[_-]?token|password|client_secret)\s*["'']?\s*[:=]|gh[pousr]_[A-Za-z0-9]{20,}|github_pat_|-----BEGIN [A-Z ]*PRIVATE KEY|SIMULATOR_RESEARCH_ARCHIVE|[A-Za-z]:[\\/]Users[\\/]|references\.tar') {
        throw 'Restricted content'
    }
}
