FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY Directory.Build.props ./
COPY mocks/MockSettlementFeed.cs mocks/MockSettlementFeed.cs
COPY mocks/AquaCo/ mocks/AquaCo/
RUN dotnet restore mocks/AquaCo/PayLink.Mock.AquaCo.csproj
RUN dotnet publish mocks/AquaCo/PayLink.Mock.AquaCo.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
COPY --from=build /app/publish .
USER $APP_UID
ENTRYPOINT ["dotnet", "PayLink.Mock.AquaCo.dll"]
