FROM mcr.microsoft.com/dotnet/sdk:10.0.405 AS build
WORKDIR /src

COPY .editorconfig global.json Directory.Build.props Directory.Packages.props ./
COPY apps/catalog-api/src/Asisya.Domain/Asisya.Domain.csproj apps/catalog-api/src/Asisya.Domain/
COPY apps/catalog-api/src/Asisya.Application/Asisya.Application.csproj apps/catalog-api/src/Asisya.Application/
COPY apps/catalog-api/src/Asisya.Infrastructure/Asisya.Infrastructure.csproj apps/catalog-api/src/Asisya.Infrastructure/
COPY apps/catalog-worker/src/Asisya.Worker/Asisya.Worker.csproj apps/catalog-worker/src/Asisya.Worker/
RUN dotnet restore apps/catalog-worker/src/Asisya.Worker/Asisya.Worker.csproj

COPY apps/catalog-api/src/Asisya.Domain/ apps/catalog-api/src/Asisya.Domain/
COPY apps/catalog-api/src/Asisya.Application/ apps/catalog-api/src/Asisya.Application/
COPY apps/catalog-api/src/Asisya.Infrastructure/ apps/catalog-api/src/Asisya.Infrastructure/
COPY apps/catalog-worker/src/ apps/catalog-worker/src/
RUN dotnet publish apps/catalog-worker/src/Asisya.Worker/Asisya.Worker.csproj -c Release -o /app/publish --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
ENV DOTNET_ENVIRONMENT=Production \
    DOTNET_NOLOGO=true \
    Worker__HealthFilePath=/tmp/asisya-worker.health
COPY --from=build /app/publish .

USER $APP_UID

HEALTHCHECK --interval=15s --timeout=5s --start-period=30s --retries=4 \
    CMD ["bash", "-c", "f=/tmp/asisya-worker.health; [ -f \"$f\" ] && [ $(( $(date +%s) - $(stat -c %Y \"$f\") )) -lt 60 ]"]
ENTRYPOINT ["dotnet", "Asisya.Worker.dll"]
