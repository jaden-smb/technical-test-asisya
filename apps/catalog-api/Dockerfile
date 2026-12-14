FROM mcr.microsoft.com/dotnet/sdk:10.0.405 AS build
WORKDIR /src

COPY .editorconfig global.json Directory.Build.props Directory.Packages.props ./
COPY apps/catalog-api/src/Asisya.Domain/Asisya.Domain.csproj apps/catalog-api/src/Asisya.Domain/
COPY apps/catalog-api/src/Asisya.Application/Asisya.Application.csproj apps/catalog-api/src/Asisya.Application/
COPY apps/catalog-api/src/Asisya.Infrastructure/Asisya.Infrastructure.csproj apps/catalog-api/src/Asisya.Infrastructure/
COPY apps/catalog-api/src/Asisya.Api/Asisya.Api.csproj apps/catalog-api/src/Asisya.Api/
RUN dotnet restore apps/catalog-api/src/Asisya.Api/Asisya.Api.csproj

COPY apps/catalog-api/src/ apps/catalog-api/src/
RUN dotnet publish apps/catalog-api/src/Asisya.Api/Asisya.Api.csproj -c Release -o /app/publish --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_NOLOGO=true
COPY --from=build /app/publish .

USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "Asisya.Api.dll"]
