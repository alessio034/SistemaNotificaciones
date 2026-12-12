# PlantillasService.gRPC/Dockerfile · se construye desde la RAÍZ del repositorio (context: ..),
# porque el contrato está en Protos/, compartido con el gateway.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Protos/ Protos/
COPY Comun/Comun.csproj Comun/
COPY PlantillasService.gRPC/PlantillasService.gRPC.csproj PlantillasService.gRPC/
RUN dotnet restore PlantillasService.gRPC/PlantillasService.gRPC.csproj
COPY Comun/ Comun/
COPY PlantillasService.gRPC/ PlantillasService.gRPC/
RUN dotnet publish PlantillasService.gRPC/PlantillasService.gRPC.csproj -c Release -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
COPY --from=build /app/publish .
EXPOSE 7005
ENTRYPOINT ["dotnet", "PlantillasService.gRPC.dll"]
