FROM mcr.microsoft.com/dotnet/sdk@sha256:6a14ece77c00a311b43289dd63ba7ae5aec70242374648fb9c32e629a1434f7d AS projects
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/Simulator.Application/Simulator.Application.csproj src/Simulator.Application/
COPY src/Simulator.Core/Simulator.Core.csproj src/Simulator.Core/

FROM projects AS build
COPY src/Simulator.WebApi/Simulator.WebApi.csproj src/Simulator.WebApi/
RUN dotnet restore --disable-parallel src/Simulator.WebApi/Simulator.WebApi.csproj -r linux-x64
COPY src/Simulator.Application/ src/Simulator.Application/
COPY src/Simulator.Core/ src/Simulator.Core/
COPY src/Simulator.WebApi/appsettings.json src/Simulator.WebApi/
COPY src/Simulator.WebApi/Configuration/ src/Simulator.WebApi/Configuration/
COPY src/Simulator.WebApi/Background/ src/Simulator.WebApi/Background/
COPY src/Simulator.WebApi/*.cs src/Simulator.WebApi/
COPY src/Simulator.WebApi/Controllers/ src/Simulator.WebApi/Controllers/
COPY src/Simulator.WebApi/Extensions/ src/Simulator.WebApi/Extensions/
COPY src/Simulator.WebApi/Integrations/ src/Simulator.WebApi/Integrations/
COPY src/Simulator.WebApi/wwwroot/ src/Simulator.WebApi/wwwroot/
RUN dotnet publish src/Simulator.WebApi/Simulator.WebApi.csproj -r linux-x64 --self-contained false -c Release --no-restore -o /out -p:DebugType=None -p:CompressionEnabled=false

# Отдельная цель только для тестов. Исходники тестов поступают отдельным контекстом.
FROM projects AS postgres-build
ENV PostgresTests=true
COPY src/Simulator.WebApi/Simulator.WebApi.csproj src/Simulator.WebApi/
COPY --from=pgtests /Simulator.Core.Tests/Simulator.Core.Tests.csproj tests/Simulator.Core.Tests/
RUN dotnet restore tests/Simulator.Core.Tests
COPY src/Simulator.Application/ src/Simulator.Application/
COPY src/Simulator.Core/ src/Simulator.Core/
COPY src/Simulator.WebApi/ src/Simulator.WebApi/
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
