# ApiGateway.BFF/Dockerfile · se construye desde la RAÍZ del repositorio (context: ..):
# usa los contratos de Protos/ y la librería Comun/.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Protos/ Protos/
COPY Comun/Comun.csproj Comun/
COPY ApiGateway.BFF/ApiGateway.BFF.csproj ApiGateway.BFF/
RUN dotnet restore ApiGateway.BFF/ApiGateway.BFF.csproj
COPY Comun/ Comun/
COPY ApiGateway.BFF/ ApiGateway.BFF/
RUN dotnet publish ApiGateway.BFF/ApiGateway.BFF.csproj -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
COPY --from=build /app/publish .
EXPOSE 5000
ENTRYPOINT ["dotnet", "ApiGateway.BFF.dll"]
