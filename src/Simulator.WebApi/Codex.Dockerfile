FROM node@sha256:115c0283a4266dd3efe6c0cd3841738842d8fd66fb8b4fd2eebbaee2ff7d27b8 AS cli
RUN npm install -g --ignore-scripts --no-audit --no-fund @openai/codex@0.171.0 && codex --version

FROM mcr.microsoft.com/dotnet/aspnet@sha256:ec42ae2b180bd5ac1bb71d9aa746edacde13428a75ebc4d859917742a63edc30 AS login
COPY --from=cli /usr/local/lib/node_modules/@openai/codex/node_modules/@openai/codex-linux-x64/vendor/x86_64-unknown-linux-musl/bin/codex /usr/local/bin/codex
COPY --from=cli /usr/local/lib/node_modules/@openai/codex/node_modules/@openai/codex-linux-x64/vendor/x86_64-unknown-linux-musl/bin/codex-code-mode-host /usr/local/bin/codex-code-mode-host
RUN echo 'f49bd4f0c0cc73cf1ec3a719009e07ce5b6e100520d023c760cc203fb37e5c6f  /usr/local/bin/codex-code-mode-host' | sha256sum -c -
ENV CODEX_HOME=/home/app/.codex
RUN install -d -o app -g app /data
RUN echo "b76a027d6b210f9a8da7aaf321dd235c700f0ef7a794d4a5314b9af6c134f0f0  /usr/local/bin/codex" | sha256sum -c - && install -d -m 700 -o app -g app "$CODEX_HOME"
USER $APP_UID
FROM mcr.microsoft.com/dotnet/sdk@sha256:6a14ece77c00a311b43289dd63ba7ae5aec70242374648fb9c32e629a1434f7d AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/Simulator.WebApi/Simulator.WebApi.csproj src/Simulator.WebApi/
COPY src/Simulator.Application/Simulator.Application.csproj src/Simulator.Application/
COPY src/Simulator.Core/Simulator.Core.csproj src/Simulator.Core/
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
RUN rm -r /out/wwwroot

FROM login AS service
WORKDIR /app
COPY --from=build /out/ ./
ENTRYPOINT ["dotnet", "Simulator.WebApi.dll"]
CMD ["coordinator"]
