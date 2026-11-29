# EnviosService/Dockerfile · se construye desde la RAÍZ del repositorio (context: ..):
# usa Protos/ (contrato de Auditoría) y la librería Comun/.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Protos/ Protos/
COPY Comun/Comun.csproj Comun/
COPY EnviosService/EnviosService.csproj EnviosService/
RUN dotnet restore EnviosService/EnviosService.csproj
COPY Comun/ Comun/
COPY EnviosService/ EnviosService/
RUN dotnet publish EnviosService/EnviosService.csproj -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
COPY --from=build /app/publish .
EXPOSE 5003
ENTRYPOINT ["dotnet", "EnviosService.dll"]
