$staticFiles = 'index.html','site.css','demo.js','research.js'
$inputsForBuild = @(
    'global.json','Directory.Build.props','Directory.Packages.props','.editorconfig'
    'src/Simulator.WebApi/Simulator.WebApi.csproj','src/Simulator.WebApi/Dockerfile','src/Simulator.WebApi/Codex.Dockerfile'
    "src/Simulator.WebApi/Program.cs","src/Simulator.WebApi/GlobalUsings.cs"
    "src/Simulator.WebApi/Controllers/HealthController.cs"
    "src/Simulator.WebApi/Controllers/ResearchController.cs"
    "src/Simulator.WebApi/Controllers/SessionsController.cs"
    "src/Simulator.WebApi/Extensions/HttpExtensions.cs"
    "src/Simulator.WebApi/Extensions/CodexExtensions.cs"
    "src/Simulator.WebApi/Extensions/ResearchExtensions.cs"
    "src/Simulator.WebApi/Extensions/MarketDataExtensions.cs"
    "src/Simulator.WebApi/Integrations/CodexService.cs"
    "src/Simulator.WebApi/Integrations/CodexRun.cs"
    "src/Simulator.WebApi/Integrations/Launch.cs"
    "src/Simulator.WebApi/Integrations/ResearchMcp.cs"
    "src/Simulator.WebApi/Integrations/ResearchHub.cs"
    "src/Simulator.WebApi/Integrations/JsonOutput.cs"
    "src/Simulator.WebApi/Integrations/DeliveryReceipts.cs"
    "src/Simulator.WebApi/Extensions/JournalExtensions.cs"
    "src/Simulator.WebApi/Background/ResearchWorker.cs"
    "src/Simulator.WebApi/Background/ResearchDelivery.cs"
    "src/Simulator.WebApi/Integrations/CoordinatorClient.cs"
    "src/Simulator.WebApi/appsettings.json"
    "src/Simulator.WebApi/Configuration/CandleCacheOptions.cs"
    "src/Simulator.WebApi/Configuration/CodexOptions.cs"
    "src/Simulator.WebApi/Configuration/CoordinatorOptions.cs"
    "src/Simulator.WebApi/Configuration/InvalidSetting.cs"
    "src/Simulator.WebApi/Configuration/PostgresOptions.cs"
    "src/Simulator.WebApi/Configuration/JournalOptions.cs"
    "src/Simulator.WebApi/Configuration/ResearchWorkerOptions.cs"
    "src/Simulator.WebApi/Configuration/StorageOptions.cs"
    "src/Simulator.WebApi/Controllers/ResearchController.Receipt.cs"
    "src/Simulator.WebApi/Extensions/HttpExtensions.RoleControllers.cs"
    "src/Simulator.WebApi/Extensions/LoggingExtensions.cs"
    "src/Simulator.WebApi/Extensions/SettingsExtensions.cs"
    "src/Simulator.WebApi/Integrations/ISessions.cs"
    "src/Simulator.WebApi/Integrations/BrowserSession.cs"
    "src/Simulator.WebApi/Integrations/BrowserSessions.cs"
    "src/Simulator.WebApi/Integrations/ProfileKey.cs"
    "src/Simulator.WebApi/Integrations/ProfileDirectory.cs"
    "src/Simulator.WebApi/Integrations/CodexProfile.cs"
    "src/Simulator.WebApi/Integrations/LoginState.cs"
    "src/Simulator.WebApi/Integrations/BybitMinutes.cs"
    "src/Simulator.WebApi/Background/CandleMonitor.cs"
    "src/Simulator.WebApi/Background/CandleWarmup.cs"
    "src/Simulator.WebApi/Integrations/CandleBudget.cs"
    "src/Simulator.WebApi/Integrations/CandleCache.cs"
    "src/Simulator.WebApi/Integrations/IBybitMinutes.cs"
    "src/Simulator.WebApi/Integrations/SimulatedMinutes.cs"
    "src/Simulator.WebApi/Integrations/HistoryLoader.cs"
    "src/Simulator.WebApi/Integrations/HistoryDownload.cs"
    "src/Simulator.WebApi/Integrations/HistoryAccess.cs"
    "src/Simulator.WebApi/Integrations/MarketSource.cs"
    "src/Simulator.WebApi/Integrations/MarketMcp.cs"
    foreach ($project in "Simulator.Application","Simulator.Core") {
        "src/$project/$project.csproj"
        foreach ($file in git ls-files -- "src/$project/*/*.cs") {
            if ($file -cmatch "^src/$project/[A-Za-z0-9]+/[A-Za-z0-9.]+\.cs$") { $file }
        }
    }
    foreach ($file in git ls-files -- 'src/Simulator.Application/Storage/Migrations/*.cs') {
        if ($file -cmatch '^src/Simulator.Application/Storage/Migrations/[A-Za-z0-9_.]+\.cs$') { $file }
    }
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
