FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props ./
COPY mocks/MockSettlementFeed.cs mocks/MockSettlementFeed.cs
COPY mocks/TopUpNet/ mocks/TopUpNet/
RUN dotnet restore mocks/TopUpNet/PayLink.Mock.TopUpNet.csproj
RUN dotnet publish mocks/TopUpNet/PayLink.Mock.TopUpNet.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080
ENV TopUpNet__DataDirectory=/data
EXPOSE 8080
COPY --from=build /app/publish .
RUN mkdir /data && chown $APP_UID /data
USER $APP_UID
ENTRYPOINT ["dotnet", "PayLink.Mock.TopUpNet.dll"]
