FROM mcr.microsoft.com/dotnet/sdk@sha256:6a14ece77c00a311b43289dd63ba7ae5aec70242374648fb9c32e629a1434f7d AS build
WORKDIR /src
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/Simulator.WebApi/Simulator.WebApi.csproj src/Simulator.WebApi/
RUN dotnet restore src/Simulator.WebApi/Simulator.WebApi.csproj
COPY .editorconfig ./
COPY src/Simulator.WebApi/Program.cs src/Simulator.WebApi/
COPY src/Simulator.WebApi/wwwroot/ src/Simulator.WebApi/wwwroot/
RUN dotnet publish src/Simulator.WebApi/Simulator.WebApi.csproj -c Release --no-restore -o /out -p:DebugType=None -p:CompressionEnabled=false

FROM mcr.microsoft.com/dotnet/aspnet@sha256:ec42ae2b180bd5ac1bb71d9aa746edacde13428a75ebc4d859917742a63edc30
WORKDIR /app
COPY --from=build /out/ ./
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "Simulator.WebApi.dll"]
