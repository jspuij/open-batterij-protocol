# OBP-knooppunt. Bouwen vanuit de map node/:  docker build -t obp-node .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish src/Obp.Node -c Release -o /app --no-self-contained

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
ENV Obp__DataDir=/data \
    Obp__Port=8443 \
    DOTNET_gcServer=0
VOLUME ["/data"]
EXPOSE 8443
USER app
ENTRYPOINT ["dotnet", "Obp.Node.dll"]
