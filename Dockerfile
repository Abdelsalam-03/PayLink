
# Stage 1: Build and publish
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build

WORKDIR /src

# Copy the project file
COPY ["src/PayLink.Api/PayLink.Api.csproj", "src/PayLink.Api/"]

# Restore dependencies
RUN dotnet restore "src/PayLink.Api/PayLink.Api.csproj"

# Copy remaining files
COPY . .

# Publish application
RUN dotnet publish "src/PayLink.Api/PayLink.Api.csproj" \
    -c Release \
    -o /app/publish \
    --no-restore

# Stage 2: Runtime
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final

WORKDIR /app

ENV ASPNETCORE_HTTP_PORTS=8080

EXPOSE 8080

COPY --from=build /app/publish .

USER $APP_UID

ENTRYPOINT ["dotnet", "PayLink.Api.dll"]
