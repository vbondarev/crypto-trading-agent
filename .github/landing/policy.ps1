$staticFiles = 'index.html','site.css','demo.js','research.js'
$inputsForBuild = @(
    'global.json','Directory.Build.props','Directory.Packages.props','.editorconfig'
    'src/Simulator.WebApi/Background/CandleMonitor.cs'
    'src/Simulator.WebApi/Background/CandleWarmup.cs'
    'src/Simulator.WebApi/Background/ResearchDelivery.cs'
    'src/Simulator.WebApi/Background/ResearchWorker.cs'
    'src/Simulator.WebApi/Codex.Dockerfile'
    'src/Simulator.WebApi/Configuration/CandleCacheOptions.cs'
    'src/Simulator.WebApi/Configuration/CoordinatorOptions.cs'
    'src/Simulator.WebApi/Configuration/ResearchWorkerOptions.cs'
    'src/Simulator.WebApi/Controllers/ResearchController.Receipt.cs'
    'src/Simulator.WebApi/Controllers/ResearchController.cs'
    'src/Simulator.WebApi/Dockerfile'
    'src/Simulator.WebApi/Extensions/CoordinatorExtensions.cs'
    'src/Simulator.WebApi/Extensions/HttpExtensions.cs'
    'src/Simulator.WebApi/Extensions/MarketDataExtensions.cs'
    'src/Simulator.WebApi/Extensions/ResearchExtensions.cs'
    'src/Simulator.WebApi/Extensions/ResearchLookup.cs'
    'src/Simulator.WebApi/Extensions/SettingsExtensions.cs'
    'src/Simulator.WebApi/GlobalUsings.cs'
    'src/Simulator.WebApi/Integrations/BrowserSession.cs'
    'src/Simulator.WebApi/Integrations/BrowserSessions.cs'
    'src/Simulator.WebApi/Integrations/BybitMinutes.cs'
    'src/Simulator.WebApi/Integrations/CandleBudget.cs'
    'src/Simulator.WebApi/Integrations/CandleCache.cs'
    'src/Simulator.WebApi/Integrations/CoordinatorClient.cs'
    'src/Simulator.WebApi/Integrations/DeliveryReceipts.cs'
    'src/Simulator.WebApi/Integrations/HistoryAccess.cs'
    'src/Simulator.WebApi/Integrations/HistoryDownload.cs'
    'src/Simulator.WebApi/Integrations/HistoryLoader.cs'
    'src/Simulator.WebApi/Integrations/IBybitMinutes.cs'
    'src/Simulator.WebApi/Integrations/MarketMcp.cs'
    'src/Simulator.WebApi/Integrations/MarketMcp.Events.cs'
    'src/Simulator.WebApi/Integrations/NewsSource.cs'
    'src/Simulator.WebApi/Integrations/NewsTransport.cs'
    'src/Simulator.WebApi/Integrations/MarketSource.cs'
    'src/Simulator.WebApi/Integrations/ResearchHub.cs'
    'src/Simulator.WebApi/Integrations/ResearchMcp.cs'
    'src/Simulator.WebApi/Integrations/SimulatedMinutes.cs'
    'src/Simulator.WebApi/Program.cs'
    'src/Simulator.WebApi/Simulator.WebApi.csproj'
    'src/Simulator.Coordinator/Configuration/CodexOptions.cs'
    'src/Simulator.Coordinator/Controllers/SessionsController.cs'
    'src/Simulator.Coordinator/Extensions/CodexExtensions.cs'
    'src/Simulator.Coordinator/Extensions/CoordinatorSettings.cs'
    'src/Simulator.Coordinator/GlobalUsings.cs'
    'src/Simulator.Coordinator/Integrations/CodexProfile.cs'
    'src/Simulator.Coordinator/Integrations/CodexRun.cs'
    'src/Simulator.Coordinator/Integrations/CodexService.cs'
    'src/Simulator.Coordinator/Integrations/ISessions.cs'
    'src/Simulator.Coordinator/Integrations/ProfileDirectory.cs'
    'src/Simulator.Coordinator/Program.cs'
    'src/Simulator.Coordinator/Simulator.Coordinator.csproj'
    'src/Simulator.Hosting/Configuration/InvalidSetting.cs'
    'src/Simulator.Hosting/Configuration/JournalOptions.cs'
    'src/Simulator.Hosting/Configuration/Startup.cs'
    'src/Simulator.Hosting/Controllers/HealthController.cs'
    'src/Simulator.Hosting/Extensions/HttpExtensions.RoleControllers.cs'
    'src/Simulator.Hosting/Extensions/JournalExtensions.cs'
    'src/Simulator.Hosting/Extensions/LoggingExtensions.cs'
    'src/Simulator.Hosting/Extensions/SettingsExtensions.cs'
    'src/Simulator.Hosting/GlobalUsings.cs'
    'src/Simulator.Hosting/Integrations/JsonOutput.cs'
    'src/Simulator.Hosting/Integrations/Launch.cs'
    'src/Simulator.Hosting/Integrations/LoginState.cs'
    'src/Simulator.Hosting/Integrations/ProfileKey.cs'
    'src/Simulator.Hosting/Simulator.Hosting.csproj'
    'src/Simulator.Hosting/appsettings.json'
    'src/Simulator.Contracts/Diagnostics/CandleProgress.cs'
    'src/Simulator.Contracts/Diagnostics/Operation.cs'
    'src/Simulator.Contracts/Diagnostics/ResearchJournal.DailyOutput.cs'
    'src/Simulator.Contracts/Diagnostics/ResearchJournal.Measurement.cs'
    'src/Simulator.Contracts/Diagnostics/ResearchJournal.Scope.cs'
    'src/Simulator.Contracts/Diagnostics/ResearchJournal.cs'
    'src/Simulator.Contracts/Simulator.Contracts.csproj'
    'src/Simulator.Contracts/Studies/Conditions.cs'
    'src/Simulator.Contracts/Studies/ConfirmedOwner.cs'
    'src/Simulator.Contracts/Studies/CoordinatorState.cs'
    'src/Simulator.Contracts/Studies/CoordinatorStatus.cs'
    'src/Simulator.Contracts/Studies/MarketCursor.cs'
    'src/Simulator.Contracts/Studies/Preparation.cs'
    'src/Simulator.Contracts/Studies/Research.cs'
    'src/Simulator.Contracts/Studies/ResearchContract.cs'
    'src/Simulator.Contracts/Studies/ResearchProtocol.cs'
    'src/Simulator.Contracts/Studies/ResearchStatus.cs'
    'src/Simulator.DatabaseHosting/Configuration/PostgresOptions.cs'
    'src/Simulator.DatabaseHosting/Configuration/StorageOptions.cs'
    'src/Simulator.DatabaseHosting/Extensions/DatabaseSettings.cs'
    'src/Simulator.DatabaseHosting/Extensions/HistoryServices.cs'
    'src/Simulator.DatabaseHosting/GlobalUsings.cs'
    'src/Simulator.DatabaseHosting/Integrations/PostgresConnection.cs'
    'src/Simulator.DatabaseHosting/Simulator.DatabaseHosting.csproj'
    'src/Simulator.Importer/Extensions/ImportSettings.cs'
    'src/Simulator.Importer/GlobalUsings.cs'
    'src/Simulator.Importer/HistoryImport.cs'
    'src/Simulator.Importer/Program.cs'
    'src/Simulator.Importer/Simulator.Importer.csproj'
    'src/Simulator.Migrator/Extensions/MigrationSettings.cs'
    'src/Simulator.Migrator/GlobalUsings.cs'
    'src/Simulator.Migrator/Program.cs'
    'src/Simulator.Migrator/Simulator.Migrator.csproj'
    "src/Simulator.Application/GlobalUsings.cs"
    foreach ($project in "Simulator.Application","Simulator.Core") {
        "src/$project/$project.csproj"
        foreach ($file in git ls-files -- "src/$project/*/*.cs") {
            if ((Test-Path -LiteralPath $file -PathType Leaf) -and $file -cmatch "^src/$project/[A-Za-z0-9]+/[A-Za-z0-9.]+\.cs$") { $file }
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
