FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY Directory.Build.props ./
COPY mocks/MockSettlementFeed.cs mocks/MockSettlementFeed.cs
COPY mocks/ElectroCo/ mocks/ElectroCo/
RUN dotnet restore mocks/ElectroCo/PayLink.Mock.ElectroCo.csproj
RUN dotnet publish mocks/ElectroCo/PayLink.Mock.ElectroCo.csproj \
    -c Release \
    -o /app/publish \
    --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app

ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080

COPY --from=build /app/publish .
USER $APP_UID
ENTRYPOINT ["dotnet", "PayLink.Mock.ElectroCo.dll"]
