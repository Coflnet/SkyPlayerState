FROM mcr.microsoft.com/dotnet/sdk:10.0-noble@sha256:20ea3ff66cb468380b277c332b64cf816a385e44179a11f43fbd9385de4b0f60 AS build
WORKDIR /build
RUN git clone --depth=1 https://github.com/Coflnet/HypixelSkyblock.git dev \
    && git -C dev fetch --depth=1 origin ec399e2aabd84f695ee52536580658ea1106d7c5 \
    && git -C dev checkout --detach ec399e2aabd84f695ee52536580658ea1106d7c5
WORKDIR /build/sky
COPY SkyPlayerState.csproj SkyPlayerState.csproj
RUN dotnet restore
COPY . .
RUN dotnet test
RUN dotnet publish -c release -o /app /p:UseAppHost=false /p:PublishReadyToRun=true

FROM ghcr.io/coflnet/aspnet:10.0-noble@sha256:0215c12aa94887b0495fbea515dbbff208916c2328cf7c351c1e35fe3e21365f
COPY --from=build --chown=$APP_UID:$APP_UID /app .

ENTRYPOINT ["dotnet", "SkyPlayerState.dll", "--hostBuilder:reloadConfigOnChange=false"]
