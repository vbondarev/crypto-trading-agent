FROM mcr.microsoft.com/dotnet/sdk@sha256:6a14ece77c00a311b43289dd63ba7ae5aec70242374648fb9c32e629a1434f7d
RUN apt-get update && apt-get install -y --no-install-recommends xz-utils=5.8.3-1ubuntu0.1 \
    && rm -rf /var/lib/apt/lists/* && xz --version && dotnet --version
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 HOME=/work/home NUGET_PACKAGES=/work/packages
WORKDIR /work/src
