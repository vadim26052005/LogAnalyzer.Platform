# Сборка backend-платформы
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src
COPY backend/*.csproj ./backend/
RUN dotnet restore backend/LogAnalyzer.Platform.csproj
COPY backend/ ./backend/
RUN dotnet publish backend/LogAnalyzer.Platform.csproj -c Release -o /app/out

# Запуск
FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS runtime
WORKDIR /app
COPY --from=build /app/out ./
# Amvera ожидает, что приложение слушает порт 8080
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "LogAnalyzer.Platform.dll"]
