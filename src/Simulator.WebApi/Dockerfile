FROM mcr.microsoft.com/dotnet/sdk@sha256:6a14ece77c00a311b43289dd63ba7ae5aec70242374648fb9c32e629a1434f7d AS projects
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/Simulator.Contracts/Simulator.Contracts.csproj src/Simulator.Contracts/
COPY src/Simulator.Hosting/Simulator.Hosting.csproj src/Simulator.Hosting/
COPY src/Simulator.DatabaseHosting/Simulator.DatabaseHosting.csproj src/Simulator.DatabaseHosting/
COPY src/Simulator.Application/Simulator.Application.csproj src/Simulator.Application/
COPY src/Simulator.Core/Simulator.Core.csproj src/Simulator.Core/

FROM projects AS build
COPY src/Simulator.WebApi/Simulator.WebApi.csproj src/Simulator.WebApi/
RUN dotnet restore --disable-parallel src/Simulator.WebApi/Simulator.WebApi.csproj -r linux-x64
COPY src/Simulator.Contracts/ src/Simulator.Contracts/
COPY src/Simulator.Hosting/ src/Simulator.Hosting/
COPY src/Simulator.DatabaseHosting/ src/Simulator.DatabaseHosting/
COPY src/Simulator.Application/ src/Simulator.Application/
COPY src/Simulator.Core/ src/Simulator.Core/
COPY src/Simulator.WebApi/ src/Simulator.WebApi/
RUN dotnet publish src/Simulator.WebApi/Simulator.WebApi.csproj -r linux-x64 --self-contained false -c Release --no-restore -o /out -p:DebugType=None -p:CompressionEnabled=false

FROM projects AS migrator-build
COPY src/Simulator.Migrator/Simulator.Migrator.csproj src/Simulator.Migrator/
RUN dotnet restore --disable-parallel src/Simulator.Migrator/Simulator.Migrator.csproj -r linux-x64
COPY src/Simulator.Contracts/ src/Simulator.Contracts/
COPY src/Simulator.Hosting/ src/Simulator.Hosting/
COPY src/Simulator.DatabaseHosting/ src/Simulator.DatabaseHosting/
COPY src/Simulator.Application/ src/Simulator.Application/
COPY src/Simulator.Core/ src/Simulator.Core/
COPY src/Simulator.Migrator/ src/Simulator.Migrator/
RUN dotnet publish src/Simulator.Migrator/Simulator.Migrator.csproj -r linux-x64 --self-contained false -c Release --no-restore -o /out -p:DebugType=None -p:CompressionEnabled=false

FROM mcr.microsoft.com/dotnet/aspnet@sha256:ec42ae2b180bd5ac1bb71d9aa746edacde13428a75ebc4d859917742a63edc30 AS migrator
WORKDIR /app
COPY --from=migrator-build /out/ ./
RUN install -d -o app -g app /data
USER $APP_UID
ENTRYPOINT ["dotnet", "Simulator.Migrator.dll"]

FROM projects AS importer-build
COPY src/Simulator.Importer/Simulator.Importer.csproj src/Simulator.Importer/
RUN dotnet restore --disable-parallel src/Simulator.Importer/Simulator.Importer.csproj -r linux-x64
COPY src/Simulator.Contracts/ src/Simulator.Contracts/
COPY src/Simulator.Hosting/ src/Simulator.Hosting/
COPY src/Simulator.DatabaseHosting/ src/Simulator.DatabaseHosting/
COPY src/Simulator.Application/ src/Simulator.Application/
COPY src/Simulator.Core/ src/Simulator.Core/
COPY src/Simulator.Importer/ src/Simulator.Importer/
RUN dotnet publish src/Simulator.Importer/Simulator.Importer.csproj -r linux-x64 --self-contained false -c Release --no-restore -o /out -p:DebugType=None -p:CompressionEnabled=false

FROM mcr.microsoft.com/dotnet/aspnet@sha256:ec42ae2b180bd5ac1bb71d9aa746edacde13428a75ebc4d859917742a63edc30 AS importer
WORKDIR /app
COPY --from=importer-build /out/ ./
RUN install -d -o app -g app /data
USER $APP_UID
ENTRYPOINT ["dotnet", "Simulator.Importer.dll"]

# Отдельная цель только для тестов. Исходники тестов поступают отдельным контекстом.
FROM projects AS postgres-build
ENV PostgresTests=true
COPY src/Simulator.WebApi/Simulator.WebApi.csproj src/Simulator.WebApi/
COPY src/Simulator.Coordinator/Simulator.Coordinator.csproj src/Simulator.Coordinator/
COPY src/Simulator.Importer/Simulator.Importer.csproj src/Simulator.Importer/
COPY src/Simulator.Migrator/Simulator.Migrator.csproj src/Simulator.Migrator/
COPY --from=pgtests /Simulator.Core.Tests/Simulator.Core.Tests.csproj tests/Simulator.Core.Tests/
RUN dotnet restore tests/Simulator.Core.Tests
COPY src/Simulator.Contracts/ src/Simulator.Contracts/
COPY src/Simulator.Hosting/ src/Simulator.Hosting/
COPY src/Simulator.DatabaseHosting/ src/Simulator.DatabaseHosting/
COPY src/Simulator.Application/ src/Simulator.Application/
COPY src/Simulator.Core/ src/Simulator.Core/
COPY src/Simulator.WebApi/ src/Simulator.WebApi/
COPY src/Simulator.Coordinator/ src/Simulator.Coordinator/
COPY src/Simulator.Importer/ src/Simulator.Importer/
COPY src/Simulator.Migrator/ src/Simulator.Migrator/
COPY --from=pgtests /Simulator.Postgres.Tests/ tests/Simulator.Postgres.Tests/
RUN dotnet build tests/Simulator.Core.Tests -c Release --no-restore

# В тестовый контейнер переносим только проверяемую сборку с зависимостями.
FROM mcr.microsoft.com/dotnet/aspnet@sha256:ec42ae2b180bd5ac1bb71d9aa746edacde13428a75ebc4d859917742a63edc30 AS postgres-tests
WORKDIR /fixture
COPY --from=postgres-build /src/tests/Simulator.Core.Tests/bin/Release/postgres/net11.0/ ./
USER $APP_UID

FROM mcr.microsoft.com/dotnet/aspnet@sha256:ec42ae2b180bd5ac1bb71d9aa746edacde13428a75ebc4d859917742a63edc30
WORKDIR /app
COPY --from=build /out/ ./
COPY bundle.json ./
RUN install -d -o app -g app /data /archive
ENV ASPNETCORE_HTTP_PORTS=8080;8081
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Simulator.WebApi.dll"]
