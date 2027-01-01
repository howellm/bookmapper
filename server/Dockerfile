# Builds the BookMapper API. Build context is the server/ folder:
#   docker build -f server/Dockerfile server
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restore first so package downloads are cached between builds.
COPY nuget.config ./
COPY BookMapper.Shared/BookMapper.Shared.csproj BookMapper.Shared/
COPY BookMapper.Api/BookMapper.Api.csproj BookMapper.Api/
RUN dotnet restore BookMapper.Api/BookMapper.Api.csproj

COPY BookMapper.Shared/ BookMapper.Shared/
COPY BookMapper.Api/ BookMapper.Api/
RUN dotnet publish BookMapper.Api/BookMapper.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app ./
ENV ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_gcServer=0
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "BookMapper.Api.dll"]
