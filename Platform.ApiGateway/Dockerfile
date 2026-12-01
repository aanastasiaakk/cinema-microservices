# API Gateway (YARP) — багатоетапна збірка (Лаб. 05, оновлено в Лаб. 10). Контекст — корінь репозиторію:
#   docker build -t gateway:v1 -f Platform.ApiGateway/Dockerfile .

# ---------- Етап 1: restore (окремий кешований шар) + build ----------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props ./
COPY Platform.ServiceDefaults/Platform.ServiceDefaults.csproj Platform.ServiceDefaults/
COPY Platform.ApiGateway/Platform.ApiGateway.csproj           Platform.ApiGateway/
RUN dotnet restore Platform.ApiGateway/Platform.ApiGateway.csproj
COPY Platform.ServiceDefaults/ Platform.ServiceDefaults/
COPY Platform.ApiGateway/      Platform.ApiGateway/
WORKDIR /src/Platform.ApiGateway
RUN dotnet build Platform.ApiGateway.csproj -c Release --no-restore -o /app/build

# ---------- Етап 2: публікація ----------
FROM build AS publish
RUN dotnet publish Platform.ApiGateway.csproj -c Release --no-restore -o /app/publish /p:UseAppHost=false

# ---------- Етап 3: фінальний образ aspnet ----------
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production
EXPOSE 8080
COPY --from=publish /app/publish .
USER $APP_UID
ENTRYPOINT ["dotnet", "Platform.ApiGateway.dll"]
