# Catalog API — багатоетапна збірка (Лаб. 05, оновлено в Лаб. 10). Контекст збірки — КОРІНЬ репозиторію
# (потрібні Directory.Build.props і сусідні проєкти):
#   docker build -t catalog-api:v1 -f Services/Catalog/Catalog.Api/Dockerfile .
# Образ SDK (~800 МБ) лише компілює; у фінальний образ aspnet (~200 МБ) копіюється результат публікації.

# ---------- Етап 1: restore + build (спершу ЛИШЕ .csproj → шар restore кешується, доки не змінюються залежності) ----------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props ./
COPY Platform.ServiceDefaults/Platform.ServiceDefaults.csproj Platform.ServiceDefaults/
COPY Platform.EventBus/Platform.EventBus.csproj               Platform.EventBus/
COPY Services/Catalog/Catalog.Domain/Catalog.Domain.csproj     Services/Catalog/Catalog.Domain/
COPY Services/Catalog/Catalog.Dal/Catalog.Dal.csproj           Services/Catalog/Catalog.Dal/
COPY Services/Catalog/Catalog.Bll/Catalog.Bll.csproj           Services/Catalog/Catalog.Bll/
COPY Services/Catalog/Catalog.Api/Catalog.Api.csproj           Services/Catalog/Catalog.Api/
RUN dotnet restore Services/Catalog/Catalog.Api/Catalog.Api.csproj
# далі — код (зміна коду не скидає кеш restore)
COPY Platform.ServiceDefaults/ Platform.ServiceDefaults/
COPY Platform.EventBus/        Platform.EventBus/
COPY Services/Catalog/         Services/Catalog/
WORKDIR /src/Services/Catalog/Catalog.Api
RUN dotnet build Catalog.Api.csproj -c Release --no-restore -o /app/build

# ---------- Етап 2: публікація ----------
FROM build AS publish
RUN dotnet publish Catalog.Api.csproj -c Release --no-restore -o /app/publish /p:UseAppHost=false

# ---------- Етап 3: фінальний образ — лише runtime ASP.NET Core ----------
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production
EXPOSE 8080
COPY --from=publish /app/publish .
USER $APP_UID
ENTRYPOINT ["dotnet", "Catalog.Api.dll"]
