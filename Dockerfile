# ---- build stage ----
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source

# Restore first (cached layer) using only project files.
COPY global.json Directory.Build.props ClinicBook.slnx ./
COPY src/ClinicBook.Domain/ClinicBook.Domain.csproj src/ClinicBook.Domain/
COPY src/ClinicBook.Api/ClinicBook.Api.csproj src/ClinicBook.Api/
RUN dotnet restore src/ClinicBook.Api/ClinicBook.Api.csproj

COPY .editorconfig ./
COPY src/ src/
RUN dotnet publish src/ClinicBook.Api/ClinicBook.Api.csproj -c Release -o /app --no-restore

# ---- runtime stage ----
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app ./

# The official image ships a non-root "app" user; never run as root.
USER $APP_UID
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "ClinicBook.Api.dll"]
