# ---- build ----
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restore first, in its own layer, so code changes do not re-download packages.
COPY global.json Directory.Build.props Directory.Packages.props .editorconfig ./
COPY src/ScoreLog.Api/ScoreLog.Api.csproj src/ScoreLog.Api/
RUN dotnet restore src/ScoreLog.Api/ScoreLog.Api.csproj

COPY src/ src/
RUN dotnet publish src/ScoreLog.Api/ScoreLog.Api.csproj -c Release -o /app --no-restore

# ---- runtime ----
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app .

# The .NET images ship a non-root "app" user; never run the API as root.
USER $APP_UID
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "ScoreLog.Api.dll"]
